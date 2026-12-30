#pragma once

// Windows prefers an on-link subnet over the TUN default route. Guard must
// still deny physical CONNECTs. Send both halves of each private prefix into
// the TUN so the existing per-user/app/IP policy makes the outbound decision.
// The router binds its own Direct sockets to the physical interface.
struct LanPrefix
{
    bool v6;
    UINT8 bits;
    array<UINT8, 16> bytes;
    auto operator<=>(const LanPrefix &) const = default;
};

vector<LanPrefix> lanRoutes(const vector<LanSubnet> &subnets)
{
    vector<LanPrefix> result;
    for (const auto &s : subnets)
    {
        const auto &a = s.network;
        int n = s.prefix;
        // Only whole RFC1918 or ULA prefixes. In particular, skip the
        // IPv4-mapped aliases used by WFP, link-local and public ranges.
        bool eligible =
            s.v6 ? n >= 7 && n < 128 && (a[0] & 0xfe) == 0xfc
                 : n < 32 && ((n >= 8 && a[0] == 10) || (n >= 12 && a[0] == 172 && (a[1] & 0xf0) == 16) ||
                              (n >= 16 && a[0] == 192 && a[1] == 168));
        if (!eligible)
            continue;
        LanPrefix half{s.v6, static_cast<UINT8>(n + 1), a};
        result.push_back(half);
        half.bytes[n / 8] |= static_cast<UINT8>(0x80 >> (n % 8));
        result.push_back(half);
    }
    sort(result.begin(), result.end());
    result.erase(unique(result.begin(), result.end()), result.end());
    return result;
}

MIB_IPFORWARD_ROW2 lanRow(const LanPrefix &p, UINT64 tun, const SOCKADDR_INET &gateway)
{
    MIB_IPFORWARD_ROW2 row{};
    InitializeIpForwardEntry(&row);
    row.InterfaceLuid.Value = tun;
    row.NextHop = gateway;
    row.Metric = 0;
    row.Protocol = MIB_IPPROTO_NETMGMT;
    row.DestinationPrefix.PrefixLength = p.bits;
    auto &address = row.DestinationPrefix.Prefix;
    address.si_family = p.v6 ? AF_INET6 : AF_INET;
    if (p.v6)
        memcpy(&address.Ipv6.sin6_addr, p.bytes.data(), 16);
    else
        memcpy(&address.Ipv4.sin_addr, p.bytes.data(), 4);
    return row;
}

struct LanRoutes
{
    struct Entry
    {
        LanPrefix prefix;
        MIB_IPFORWARD_ROW2 row;
    };
    vector<Entry> owned;

    ~LanRoutes()
    {
        for (auto &entry : owned)
            DeleteIpForwardEntry2(&entry.row);
    }

    void sync(UINT64 tun, const vector<LanSubnet> &subnets)
    {
        auto wanted = lanRoutes(subnets);
        // Use the live TUN's gateways. The interface can appear before
        // sing-box finishes installing its routes, or be recreated on reload.
        SOCKADDR_INET gateways[2]{};
        MIB_IPFORWARD_TABLE2 *table = nullptr;
        if (tun && !wanted.empty() && GetIpForwardTable2(AF_UNSPEC, &table) == NO_ERROR)
        {
            for (ULONG i = 0; i < table->NumEntries; ++i)
            {
                const auto &r = table->Table[i];
                if (r.InterfaceLuid.Value == tun && r.DestinationPrefix.PrefixLength == 0)
                    gateways[r.NextHop.si_family == AF_INET6] = r.NextHop;
            }
            FreeMibTable(table);
        }
        reconcile(tun, wanted, gateways, GetIpForwardEntry2, DeleteIpForwardEntry2, CreateIpForwardEntry2);
    }

    void reconcile(UINT64 tun, const vector<LanPrefix> &wanted, const SOCKADDR_INET (&gateways)[2],
                   auto lookup, auto removeRoute, auto create)
    {
        erase_if(owned, [&](Entry &e) {
            const auto &gateway = gateways[e.prefix.v6];
            if (tun == e.row.InterfaceLuid.Value && binary_search(wanted.begin(), wanted.end(), e.prefix) &&
                memcmp(&gateway, &e.row.NextHop, sizeof(gateway)) == 0)
            {
                auto check = e.row;
                return lookup(&check) == ERROR_NOT_FOUND;
            }
            DWORD status = removeRoute(&e.row);
            return status == NO_ERROR || status == ERROR_NOT_FOUND;
        });
        for (const auto &p : wanted)
        {
            const auto &gateway = gateways[p.v6];
            if (gateway.si_family != (p.v6 ? AF_INET6 : AF_INET) ||
                any_of(owned.begin(), owned.end(), [&](const Entry &e) { return e.prefix == p; }))
                continue;
            auto row = lanRow(p, tun, gateway);
            // Never adopt or remove a route installed by someone else. A
            // failed addition leaves physical lockdown intact. Retry next poll.
            if (create(&row) == NO_ERROR)
                owned.push_back({p, row});
        }
    }
};
