#pragma once

#include <array>
#include <memory>

// FWPS_FIELD_ALE_AUTH_RECV_ACCEPT_V4/V6_CURRENT_PROFILE_ID and ORIGINAL_PROFILE_ID
// use WFP's numbering (Public 1, Private 2, Domain 3). NLM categories start at 0.
constexpr UINT32 privateProfileId = 2;

// Both directions of a connection initiated by a peer are checked at
// RECV_ACCEPT. Never grant a physical CONNECT exception.
struct LanSubnet
{
    UINT64 luid;
    bool v6;
    UINT8 prefix;
    array<UINT8, 16> network{};
    auto operator<=>(const LanSubnet &) const = default;

    int permit(int id, auto add) const
    {
        FWP_V4_ADDR_AND_MASK v4{};
        FWP_V6_ADDR_AND_MASK v6Mask{};
        Cond local{};
        local.fieldKey = FWPM_CONDITION_IP_LOCAL_ADDRESS;
        local.matchType = FWP_MATCH_EQUAL;
        if (v6)
        {
            copy(network.begin(), network.end(), v6Mask.addr);
            v6Mask.prefixLength = prefix;
            local.conditionValue.type = FWP_V6_ADDR_MASK;
            local.conditionValue.v6AddrMask = &v6Mask;
        }
        else
        {
            // WFP uses host byte order for both IPv4 fields.
            memcpy(&v4.addr, network.data(), sizeof(v4.addr));
            v4.addr = _byteswap_ulong(v4.addr);
            v4.mask = UINT32_MAX << (32 - prefix);
            local.conditionValue.type = FWP_V4_ADDR_MASK;
            local.conditionValue.v4AddrMask = &v4;
        }
        Cond peer = local;
        peer.fieldKey = FWPM_CONDITION_IP_REMOTE_ADDRESS;
        const auto &layer = v6 ? FWPM_LAYER_ALE_AUTH_RECV_ACCEPT_V6 : FWPM_LAYER_ALE_AUTH_RECV_ACCEPT_V4;
        auto tcp = cond(FWPM_CONDITION_IP_PROTOCOL, FWP_UINT8, IPPROTO_TCP);
        auto adapter = cond(FWPM_CONDITION_IP_LOCAL_INTERFACE, FWP_UINT64, (UINT64)&luid);
        auto original = cond(FWPM_CONDITION_ORIGINAL_PROFILE_ID, FWP_UINT32, privateProfileId);
        auto current = cond(FWPM_CONDITION_CURRENT_PROFILE_ID, FWP_UINT32, privateProfileId);
        add(id++, layer, 0, true,
            {tcp, adapter, original, current, local, peer,
             cond(FWPM_CONDITION_IP_ARRIVAL_INTERFACE, FWP_UINT64, (UINT64)&luid)});
        // On a reply ALE can reauthorize the inbound flow with empty arrival
        // fields. Require the same physical adapter as the actual next hop.
        add(id++, layer, 0, true,
            {tcp, adapter, original, current, local, peer,
             cond(FWPM_CONDITION_FLAGS, FWP_UINT32, FWP_CONDITION_FLAG_IS_REAUTHORIZE,
                  FWP_MATCH_FLAGS_ALL_SET),
             cond(FWPM_CONDITION_IP_ARRIVAL_INTERFACE, FWP_EMPTY, 0),
             cond(FWPM_CONDITION_IP_NEXTHOP_INTERFACE, FWP_UINT64, (UINT64)&luid)});
        return id;
    }
};

void appendLanSubnets(vector<LanSubnet> &result, const MIB_UNICASTIPADDRESS_ROW &address,
                      const MIB_IF_ROW2 &adapter)
{
    bool v6 = address.Address.si_family == AF_INET6;
    UINT8 bits = address.OnLinkPrefixLength;
    if ((!v6 && address.Address.si_family != AF_INET) || !bits || bits >= (v6 ? 128 : 32) ||
        address.DadState != IpDadStatePreferred || !address.ValidLifetime || !address.InterfaceLuid.Value ||
        adapter.InterfaceLuid.Value != address.InterfaceLuid.Value || adapter.OperStatus != IfOperStatusUp ||
        !adapter.InterfaceAndOperStatusFlags.HardwareInterface ||
        (adapter.Type != IF_TYPE_ETHERNET_CSMACD && adapter.Type != IF_TYPE_IEEE80211))
        return;

    LanSubnet subnet{address.InterfaceLuid.Value, v6, bits};
    const void *bytes = v6 ? static_cast<const void *>(&address.Address.Ipv6.sin6_addr)
                           : static_cast<const void *>(&address.Address.Ipv4.sin_addr);
    memcpy(subnet.network.data(), bytes, (bits + 7) / 8);
    if (bits % 8)
        subnet.network[bits / 8] &= static_cast<UINT8>(0xff << (8 - bits % 8));
    result.push_back(subnet);

    // Windows can classify an IPv4 connection to a dual-stack listener only
    // at RECV_ACCEPT_V6. Match both endpoints under ::ffff:0:0/96 with the
    // same IPv4 prefix, interface and profile as the native IPv4 permit.
    if (!v6)
    {
        LanSubnet mapped{subnet.luid, true, static_cast<UINT8>(96 + bits)};
        mapped.network[10] = mapped.network[11] = 0xff;
        copy_n(subnet.network.begin(), 4, mapped.network.begin() + 12);
        result.push_back(mapped);
    }
}

vector<LanSubnet> lanSubnets()
{
    MIB_UNICASTIPADDRESS_TABLE *addresses = nullptr;
    if (GetUnicastIpAddressTable(AF_UNSPEC, &addresses) != NO_ERROR)
        return {};
    unique_ptr<MIB_UNICASTIPADDRESS_TABLE, decltype(&FreeMibTable)> table(addresses, FreeMibTable);
    vector<LanSubnet> result;
    for (ULONG i = 0; i < table->NumEntries; ++i)
    {
        const auto &address = table->Table[i];
        MIB_IF_ROW2 adapter{};
        adapter.InterfaceLuid = address.InterfaceLuid;
        if (GetIfEntry2Ex(MibIfEntryNormalWithoutStatistics, &adapter) != NO_ERROR)
            continue;
        appendLanSubnets(result, address, adapter);
    }
    // IPv6 privacy addresses can share the same prefix. Ignore table order.
    sort(result.begin(), result.end());
    result.erase(unique(result.begin(), result.end()), result.end());
    return result;
}

constexpr int firstLanFilter = 301;

int addLanFilters(HANDLE h, const vector<LanSubnet> &subnets, int index = firstLanFilter)
{
    for (const auto &subnet : subnets)
        index = subnet.permit(index, [&](int number, const GUID &layer, DWORD flags, bool allow,
                                         initializer_list<Cond> conditions) {
            filter(h, number, layer, flags, allow, conditions);
        });
    return index;
}
