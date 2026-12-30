#include "RouterRuntime.hpp"
#include "RouterUpgrade.hpp"

static bool checkRouteChanges()
{
    // Exercise the same ownership and retry logic without changing the host.
    LanRoutes routes;
    SOCKADDR_INET gateways[2]{};
    gateways[0].si_family = AF_INET;
    auto wanted = lanRoutes({{42, false, 24, {192, 168, 1}}});
    int adds = 0, removes = 0;
    bool missing = false;
    auto sync = [&](UINT64 id) {
        routes.reconcile(
            id, wanted, gateways, [&](auto *) { return missing ? ERROR_NOT_FOUND : NO_ERROR; },
            [&](auto *) {
                ++removes;
                return NO_ERROR;
            },
            [&](auto *) { return ++adds == 1 ? ERROR_OBJECT_ALREADY_EXISTS : NO_ERROR; });
    };
    sync(77);
    bool ok = adds == 2 && routes.owned.size() == 1;
    sync(77);
    ok = ok && adds == 3 && removes == 0 && routes.owned.size() == 2;
    missing = true;
    sync(77);
    missing = false;
    ok = ok && adds == 5 && removes == 0;
    sync(88);
    ok = ok && adds == 7 && removes == 2;
    wanted.clear();
    sync(0);
    ok = ok && removes == 4 && routes.owned.empty();
    routes.owned.clear(); // Never pass a test row to IP Helper, even on failure.
    return ok;
}

static bool checkLanRoutes()
{
    LanSubnet home{42, false, 24, {192, 168, 1}};
    LanSubnet alias{43, false, 24, {192, 168, 1}};
    LanSubnet wide{42, false, 21, {172, 31, 24}};
    LanSubnet ula{42, true, 61, {0xfd, 0x12, 0x34, 0x56, 0x78, 0x9a, 0xbc, 0xd8}};
    auto routes = lanRoutes({home, alias, wide, ula, {42, false, 8, {10}}});
    auto has = [&](LanPrefix p) { return binary_search(routes.begin(), routes.end(), p); };
    if (routes.size() != 8 || !has({false, 25, {192, 168, 1, 0}}) || !has({false, 25, {192, 168, 1, 128}}) ||
        !has({false, 22, {172, 31, 28}}) ||
        !has({true, 62, {0xfd, 0x12, 0x34, 0x56, 0x78, 0x9a, 0xbc, 0xdc}}) || !has({false, 9, {10, 128}}))
        return false;
    if (!lanRoutes({{42, false, 7, {10}},
                    {42, false, 11, {172, 16}},
                    {42, false, 15, {192, 168}},
                    {42, false, 24, {172, 32}},
                    {42, false, 24, {203, 0, 113}},
                    {42, false, 16, {169, 254}},
                    {42, true, 64, {0xfe, 0x80}},
                    {42, true, 120, {0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 255, 255, 192, 168, 1}}})
             .empty())
        return false;
    SOCKADDR_INET gateway{};
    gateway.si_family = AF_INET;
    gateway.Ipv4.sin_addr.S_un.S_addr = _byteswap_ulong(0xac1de302);
    auto row = lanRow({false, 25, {192, 168, 1}}, 77, gateway);
    return row.InterfaceLuid.Value == 77 && row.DestinationPrefix.PrefixLength == 25 &&
           row.DestinationPrefix.Prefix.si_family == AF_INET &&
           row.DestinationPrefix.Prefix.Ipv4.sin_addr.S_un.S_addr == _byteswap_ulong(0xc0a80100) &&
           row.NextHop.Ipv4.sin_addr.S_un.S_addr == gateway.Ipv4.sin_addr.S_un.S_addr;
}

static bool checkLanFilter(const LanSubnet &subnet, UINT64 luid, bool v6, bool mapped)
{
    constexpr int start = 317;
    int expectedId = start;
    bool valid = true;
    int next = subnet.permit(start, [&](int id, const GUID &layer, DWORD flags, bool allow,
                                        initializer_list<Cond> conditions) {
        bool reauthorize = expectedId == start + 1;
        auto matches = [&](const GUID &field, auto test, FWP_MATCH_TYPE match = FWP_MATCH_EQUAL) {
            return any_of(conditions.begin(), conditions.end(), [&](const Cond &c) {
                return IsEqualGUID(c.fieldKey, field) && c.matchType == match && test(c.conditionValue);
            });
        };
        auto privateProfile = [](const auto &v) { return v.type == FWP_UINT32 && v.uint32 == 2; };
        auto sameAdapter = [&](const auto &v) {
            return v.type == FWP_UINT64 && v.uint64 && *v.uint64 == luid;
        };
        auto sameSubnet = [&](const auto &v) {
            if (!v6)
                return v.type == FWP_V4_ADDR_MASK && v.v4AddrMask && v.v4AddrMask->addr == 0xc0a81800 &&
                       v.v4AddrMask->mask == 0xfffff800;
            const UINT8 network[16] = {0xfd, 0x12, 0x34, 0x56, 0x78, 0x9a, 0xbc, 0xd8};
            const UINT8 mappedNetwork[16] = {0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0xff, 0xff, 192, 168, 24, 0};
            return v.type == FWP_V6_ADDR_MASK && v.v6AddrMask &&
                   v.v6AddrMask->prefixLength == (mapped ? 117 : 61) &&
                   memcmp(v.v6AddrMask->addr, mapped ? mappedNetwork : network, sizeof(network)) == 0;
        };
        const auto &expected = v6 ? FWPM_LAYER_ALE_AUTH_RECV_ACCEPT_V6 : FWPM_LAYER_ALE_AUTH_RECV_ACCEPT_V4;
        // Outbound reauthorization has a next-hop interface instead of an arrival interface.
        bool direction =
            reauthorize
                ? conditions.size() == 9 && matches(FWPM_CONDITION_IP_NEXTHOP_INTERFACE, sameAdapter) &&
                      matches(FWPM_CONDITION_IP_ARRIVAL_INTERFACE,
                              [](const auto &v) { return v.type == FWP_EMPTY; }) &&
                      matches(
                          FWPM_CONDITION_FLAGS,
                          [](const auto &v) {
                              return v.type == FWP_UINT32 && v.uint32 == FWP_CONDITION_FLAG_IS_REAUTHORIZE;
                          },
                          FWP_MATCH_FLAGS_ALL_SET)
                : conditions.size() == 7 && matches(FWPM_CONDITION_IP_ARRIVAL_INTERFACE, sameAdapter);
        valid = valid && id == expectedId && IsEqualGUID(layer, expected) && flags == 0 && allow &&
                direction &&
                matches(FWPM_CONDITION_IP_PROTOCOL,
                        [](const auto &v) { return v.type == FWP_UINT8 && v.uint8 == IPPROTO_TCP; }) &&
                matches(FWPM_CONDITION_CURRENT_PROFILE_ID, privateProfile) &&
                matches(FWPM_CONDITION_ORIGINAL_PROFILE_ID, privateProfile) &&
                matches(FWPM_CONDITION_IP_LOCAL_INTERFACE, sameAdapter) &&
                matches(FWPM_CONDITION_IP_REMOTE_ADDRESS, sameSubnet) &&
                matches(FWPM_CONDITION_IP_LOCAL_ADDRESS, sameSubnet);
        ++expectedId;
    });
    return expectedId == start + 2 && next == expectedId && valid;
}

static bool checkLanPermit(bool v6)
{
    MIB_IF_ROW2 adapter{};
    adapter.InterfaceLuid.Value = 0x1234567800000000ULL;
    adapter.Type = v6 ? IF_TYPE_IEEE80211 : IF_TYPE_ETHERNET_CSMACD;
    adapter.InterfaceAndOperStatusFlags.HardwareInterface = true;
    adapter.OperStatus = IfOperStatusUp;
    MIB_UNICASTIPADDRESS_ROW row{};
    row.InterfaceLuid = adapter.InterfaceLuid;
    row.DadState = IpDadStatePreferred;
    row.ValidLifetime = row.PreferredLifetime = 3600;
    row.Address.si_family = v6 ? AF_INET6 : AF_INET;
    row.OnLinkPrefixLength = v6 ? 61 : 21;
    const UINT8 ip6[16] = {0xfd, 0x12, 0x34, 0x56, 0x78, 0x9a, 0xbc, 0xdf, 1, 2, 3, 4, 5, 6, 7, 8};
    if (v6)
        memcpy(&row.Address.Ipv6.sin6_addr, ip6, sizeof(ip6));
    else
        row.Address.Ipv4.sin_addr.S_un.S_addr = _byteswap_ulong(0xc0a81f2f); // 192.168.31.47

    vector<LanSubnet> permits;
    appendLanSubnets(permits, row, adapter);
    if (permits.size() != (v6 ? 1u : 2u) ||
        !checkLanFilter(permits.front(), adapter.InterfaceLuid.Value, v6, false))
        return false;
    // A dual-stack listener can receive IPv4 traffic at the IPv6 ALE layer.
    if (!v6 && !checkLanFilter(permits.back(), adapter.InterfaceLuid.Value, true, true))
        return false;

    auto rejected = [](const auto &address, const auto &link) {
        vector<LanSubnet> result;
        appendLanSubnets(result, address, link);
        return result.empty();
    };
    for (int prefix : {0, v6 ? 128 : 32, v6 ? 129 : 33, 255})
    {
        auto invalid = row;
        invalid.OnLinkPrefixLength = static_cast<UINT8>(prefix);
        if (!rejected(invalid, adapter))
            return false;
    }
    auto invalid = row;
    invalid.Address.si_family = AF_UNSPEC;
    if (!rejected(invalid, adapter))
        return false;
    invalid = row;
    invalid.DadState = IpDadStateTentative;
    if (!rejected(invalid, adapter))
        return false;
    auto other = adapter;
    other.OperStatus = IfOperStatusDown;
    if (!rejected(row, other))
        return false;
    other = adapter;
    other.InterfaceAndOperStatusFlags.HardwareInterface = false;
    if (!rejected(row, other))
        return false;
    other = adapter;
    other.Type = IF_TYPE_PPP;
    return rejected(row, other);
}

static bool checkDecisionRecords()
{
    TrafficLog log;
    log.structured = true;
    const string first = "1000\ttcp\t10.0.0.1:5000\t198.19.0.1:443\texample.org\tC:\\Apps\\Player.exe"
                         "\tDirect\t0\tS-1-5-21-1-2-3-1001\t12\t1\t0";
    const string next = "1010\tudp\t[fd6a:726c:1::1]:4311\t[2001:db8::1]:443\t\t\tBlock\t1\t\t14\t3\t2";
    auto feed = [&](const string &record) { return log.observe("HAPPY2\t" + record, 1100); };
    if (feed(first) != first + '\n' || !feed(first).empty() || feed(next) != next + '\n' ||
        !log.observe("DEBUG[0001] [34 1ms] router: match[4] => reject", 1100).empty())
        return false;
    const string prefix = "1010\ttcp\t10.0.0.1:5000\t10.0.0.2:443\t";
    const string valid = prefix + "\t\tDirect\t0\t\t0\t4\t2";
    for (auto tail : {"\t\tDirect\t0\t\t0\t4\t1", "\t\tDirect\t0\t\t0\t4\t2\tunexpected",
                      "\t\tDirect\t0\t\t0\t4", "\t\tDirect\t0\t\t0\t4\t2\n", "\t\tDirect\t0\t\t-1\t4\t2",
                      "\t\tDirect\t0\tS-1-5-21-1-2-3-1001\t0\t4\t2", "\t\tOther\t0\t\t0\t4\t2",
                      "https://example.org/private\t\tDirect\t0\t\t0\t4\t2"})
        if (!feed(prefix + tail).empty())
            return false;
    return feed(string(4096, 'x')).empty() && feed(valid) == valid + '\n' && log.flows.empty();
}

// The standalone Start menu recovery UI must work without loading the editor.
// Only interactive prompts read the two-byte language preference.
static bool russianPrompts()
{
    PWSTR dir = nullptr;
    if (FAILED(SHGetKnownFolderPath(FOLDERID_LocalAppData, 0, nullptr, &dir)))
        return false;
    wstring path = wstring(dir) + L"\\RouteLock\\language.txt";
    CoTaskMemFree(dir);
    Handle file(CreateFileW(
        path.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr,
        OPEN_EXISTING, FILE_FLAG_OPEN_REPARSE_POINT | SECURITY_SQOS_PRESENT | SECURITY_ANONYMOUS, nullptr));
    char code[3]{};
    DWORD count = 0;
    return file.h != INVALID_HANDLE_VALUE && GetFileType(file.h) == FILE_TYPE_DISK &&
           ReadFile(file.h, code, sizeof(code), &count, nullptr) && count == 2 &&
           string_view(code, 2) == "ru";
}

int WINAPI wWinMain(HINSTANCE, HINSTANCE, LPWSTR line, int)
{
    bool interactive = !*line;
    bool ru = false;
    try
    {
        PWSTR dir = nullptr;
        if (FAILED(SHGetKnownFolderPath(FOLDERID_ProgramFiles, 0, nullptr, &dir)))
            return 2;
        root = wstring(dir) + L"\\RouteLock";
        CoTaskMemFree(dir);
        core = root + L"\\Private\\sing-box.exe";
        wstring arg(line);
        if (interactive || arg == L"rescue-ui")
            ru = russianPrompts();
        if (arg == L"upgrade-unlocked" || arg == L"uninstall-check")
        {
            Engine e;
            Service live;
            if (armed(e.h))
                return ERROR_INVALID_STATE;
            if (!live.svcHandle)
                return arg == L"uninstall-check" ? 0 : ERROR_INVALID_STATE;
            if (live.state() != SERVICE_STOPPED)
                return ERROR_INVALID_STATE;
            alignas(QUERY_SERVICE_CONFIGW) BYTE config[8192]{};
            auto cfg = reinterpret_cast<QUERY_SERVICE_CONFIGW *>(config);
            DWORD size = 0;
            win(QueryServiceConfigW(live.svcHandle, cfg, sizeof(config), &size));
            return cfg->dwStartType == SERVICE_DEMAND_START ? 0 : ERROR_INVALID_STATE;
        }
        if (arg == L"upgrade-check" || arg == L"upgrade-stop" || arg == L"upgrade-start")
        {
            upgradeService(arg);
            return 0;
        }
        if (arg == L"check-counters")
        {
            TrialWindow trial(500);
            for (auto now : {500ULL, 1500ULL, 2500ULL, 3500ULL})
                if (trial.expired(now))
                    return 1; // Initial launch, two reloads and a rollback.
            trial.failed();
            if (trial.expired(120499) || !trial.expired(120500))
                return 1;
            trial.failed();
            if (!trial.expired(4000))
                return 1;
            FWPM_FILTER0 block{};
            block.subLayerKey = sub;
            block.layerKey = layers[0];
            block.action.type = FWP_ACTION_BLOCK;
            block.flags = FWPM_FILTER_FLAG_PERSISTENT;
            if (!persistentBlock(block, layers[0]) || persistentBlock(block, layers[1]))
                return 1;
            block.flags = 0;
            if (persistentBlock(block, layers[0]))
                return 1;
            block.flags = FWPM_FILTER_FLAG_PERSISTENT | FWPM_FILTER_FLAG_DISABLED;
            if (persistentBlock(block, layers[0]))
                return 1;
            block.flags = FWPM_FILTER_FLAG_PERSISTENT;
            block.numFilterConditions = 1;
            if (persistentBlock(block, layers[0]))
                return 1;
            block.numFilterConditions = 0;
            block.action.type = FWP_ACTION_PERMIT;
            if (persistentBlock(block, layers[0]))
                return 1;
            if (!checkRouteChanges() || !checkLanRoutes() || !checkLanPermit(false) ||
                !checkLanPermit(true) || !checkDecisionRecords())
                return 1;
            TrafficLog log;
            auto feed = [&](string_view text) { return log.observe(text, 1000); };
            feed("INFO[0001] [34 0ms] inbound/tun[tun-in]: inbound connection from 172.29.227.1:4578");
            feed("INFO[0001] [46 0ms] inbound/tun[tun-in]: inbound packet connection from "
                 "[fd6a:726c:1::1]:4311");
            feed("INFO[0001] [34 0ms] inbound/tun[tun-in]: inbound connection to 198.19.0.2:443");
            feed("INFO[0001] [46 0ms] inbound/tun[tun-in]: inbound packet connection to [2001:db8::1]:443");
            feed("INFO[0001] [34 1ms] router: found process path: C:\\Apps\\Player.exe");
            feed("DEBUG[0001] [34 1ms] router: found fakeip domain: example.org");
            if (!feed("DEBUG[0001] [34 1ms] router: match[4] => resolve(dns-test)").empty() ||
                feed("DEBUG[0001] [46 1ms] router: match[1] port=443 => reject") !=
                    "1000\tudp\t[fd6a:726c:1::1]:4311\t[2001:db8::1]:443\t\t\tBlock\t0\n" ||
                feed("DEBUG[0001] [34 1ms] router: match[5] => route(0123456789abcdef0123456789abcdef)") !=
                    "1000\ttcp\t172.29.227.1:4578\t198.19.0.2:443\texample.org\tC:\\Apps\\Player."
                    "exe\t0123456789abcdef0123456789abcdef\t1\n" ||
                !feed("DEBUG[0001] [34 1ms] router: match[6] => route(Direct)").empty())
                return 1;
            feed("INFO[0001] [99 0ms] inbound/socks[profile-ping]: inbound connection from 127.0.0.1:1234");
            if (!log.flows.empty())
                return 1;
            auto ownerEvent = [&](string_view sid, string_view path, string condition = "") {
                feed("INFO[0001] [7 0ms] inbound/tun[tun-in]: inbound connection from 10.0.0.1:5000");
                feed("INFO[0001] [7 0ms] inbound/tun[tun-in]: inbound connection to 10.0.0.2:443");
                if (!sid.empty())
                    feed("INFO[0001] [7 1ms] router: found process owner: " + string(sid));
                feed("INFO[0001] [7 1ms] router: found process path: " + string(path));
                return feed("DEBUG[0001] [7 1ms] router: match[1]" + condition + " => route(Direct)");
            };
            const string prefix = "1000\ttcp\t10.0.0.1:5000\t10.0.0.2:443\t\t";
            const string image = "C:\\Apps\\Player.exe";
            for (auto sid : {"S-1-5-21-1-2-3-1001", "S-1-12-1-4294967295-0-3-4"})
            {
                const string user = " user=" + string(sid);
                if (ownerEvent(sid, image) != prefix + image + "\tDirect\t1\t" + sid + "\n" ||
                    ownerEvent(sid, image, user) != prefix + image + "\tDirect\t1\t" + sid + "\n" ||
                    ownerEvent(sid, image, user + " domain=example.org") !=
                        prefix + image + "\tDirect\t0\t" + sid + "\n" ||
                    ownerEvent(sid, image, " process_path=" + image + user) !=
                        prefix + image + "\tDirect\t0\t" + sid + "\n")
                    return 1;
            }
            for (auto sid : {"", "S-1-5-18", "S-1-5-21-1-2-3-01", "S-1-5-21-1-2-3-4294967296",
                             "S-1-5-21-1-2-3-4-extra", "S-1-5-21-1-2-3-"})
                if (ownerEvent(sid, image) != prefix + image + "\tDirect\t1\n")
                    return 1;
            const string misleading = "C:\\found process owner: S-1-5-21-1-2-3-4.exe";
            if (ownerEvent("", misleading) != prefix + misleading + "\tDirect\t1\n" ||
                ownerEvent("S-1-5-21-1-2-3-1001", "") != prefix + "\tDirect\t1\n")
                return 1;
            Child test;
            Handle wr;
            DWORD written = 0;
            win(CreatePipe(&test.errors.h, &wr.h, nullptr, 0));
            string a = "ERROR[0000] router: missing fake",
                   b = "ip record for private.invalid\nDNS: exchange failed\n";
            win(WriteFile(wr.h, a.data(), (DWORD)a.size(), &written, nullptr));
            test.drain();
            if (test.counts.summary() != " 0 0 0 0 0")
                return 1;
            win(WriteFile(wr.h, b.data(), (DWORD)b.size(), &written, nullptr));
            test.drain();
            test.counts.add("access is denied\nconnection reset by peer\noperation timed out\n");
            test.counts.add("INFO[0000] router: access is denied\nDEBUG[0000] dns: lookup example.org\n");
            test.counts.add(string(7000, 'x') + "\nERROR router: missing fakeip record\n");
            return test.counts.summary() == " 2 1 1 1 1" && test.counts.used == 0 ? 0 : 1;
        }
        if (arg == L"service")
        {
            SERVICE_TABLE_ENTRYW table[] = {{(LPWSTR)svc, mainSvc}, {nullptr, nullptr}};
            win(StartServiceCtrlDispatcherW(table));
            return 0;
        }
        if (interactive)
        {
            if (MessageBoxW(nullptr,
                            ru ? L"Остановить Happy и удалить только сетевые фильтры Happy? Все приложения "
                                 L"снова получат обычный доступ к сети Windows."
                               : L"Stop Happy and remove only its network filters? All applications will "
                                 L"regain normal Windows network access.",
                            ru ? L"Happy  /  Аварийная разблокировка" : L"Happy  /  Emergency unlock",
                            MB_YESNO | MB_DEFBUTTON2 | MB_ICONWARNING) != IDYES)
                return 0;
            if (!IsUserAnAdmin())
            {
                wchar_t path[32768]{};
                GetModuleFileNameW(nullptr, path, 32768);
                auto r = ShellExecuteW(nullptr, L"runas", path, L"rescue-ui", nullptr, SW_SHOWNORMAL);
                return (INT_PTR)r <= 32 ? 5 : 0;
            }
            arg = L"rescue-ui";
        }
        interactive = arg == L"rescue-ui";
        if (arg == L"rescue" || interactive)
        {
            rescue();
            if (interactive)
                MessageBoxW(
                    nullptr,
                    ru ? L"Фильтры Happy удалены. Восстановлены прежние правила доступа к сети Windows."
                       : L"Happy filters removed. Windows network access is restored to its previous policy.",
                    L"Happy", MB_OK);
            return 0;
        }
        if (arg == L"install" || arg == L"trial")
        {
            if (arg == L"install")
            {
                Engine e;
                if (armed(e.h))
                    return ERROR_ALREADY_EXISTS;
                {
                    Tx t(e.h);
                    ensureLayer(e.h);
                    policy(e.h, true);
                    addLanFilters(e.h, lanSubnets());
                } // No commit, no change to traffic.
                Service live(true);
                return 0;
            }
            Service live(true);
            Engine e;
            if (armed(e.h) || live.state() != SERVICE_STOPPED)
                return ERROR_ALREADY_EXISTS;
            const wchar_t *args[] = {L"trial"};
            win(StartServiceW(live.svcHandle, 1, args));
            for (int n = 0; n < 100; n++)
            {
                DWORD s = live.state();
                if (s == SERVICE_RUNNING)
                    return 0;
                if (s == SERVICE_STOPPED)
                    return ERROR_SERVICE_NOT_ACTIVE;
                Sleep(100);
            }
            return ERROR_TIMEOUT;
        }
        if (arg == L"keep" || arg == L"apply")
        {
            Service live;
            if (!live.svcHandle)
                return ERROR_SERVICE_DOES_NOT_EXIST;
            if (arg == L"apply" && live.state() == SERVICE_STOPPED)
            {
                Engine e;
                if (!armed(e.h))
                    return ERROR_INVALID_STATE;
                win(StartServiceW(live.svcHandle, 0, nullptr));
            }
            else
                live.command(arg == L"keep" ? 128 : 129);
            return 0;
        }
        if (arg == L"audit")
        {
            Engine e;
            return armed(e.h) ? 21 : 0;
        }
        return ERROR_INVALID_PARAMETER;
    }
    catch (DWORD err)
    {
        if (interactive)
            MessageBoxW(
                nullptr,
                (ru ? L"Восстановление не удалось. Код ошибки Windows " + to_wstring(err) +
                          L". Повторите попытку от имени администратора."
                    : L"Recovery failed. Windows error " + to_wstring(err) + L". Retry as administrator.")
                    .c_str(),
                L"Happy", MB_OK | MB_ICONERROR);
        return (int)err;
    }
    catch (...)
    {
        return 1;
    }
}
