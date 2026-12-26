#pragma once

// These commands run from a verified, staged copy, independent of the service
// image being exchanged. Never install/uninstall filters, change start mode
// or enable a stopped, unprotected machine. Emergency Unlock wins.
static bool persistentBlock(const FWPM_FILTER0 &rule, const GUID &layer)
{
    return IsEqualGUID(rule.subLayerKey, sub) && IsEqualGUID(rule.layerKey, layer) &&
           rule.action.type == FWP_ACTION_BLOCK && rule.numFilterConditions == 0 &&
           (rule.flags & FWPM_FILTER_FLAG_PERSISTENT) && !(rule.flags & FWPM_FILTER_FLAG_DISABLED);
}

static void checkUpgrade(Service &live, HANDLE engine)
{
    if (!live.svcHandle)
        throw DWORD(ERROR_SERVICE_DOES_NOT_EXIST);
    DWORD size = 0;
    alignas(QUERY_SERVICE_CONFIGW) BYTE data[8192];
    auto cfg = reinterpret_cast<QUERY_SERVICE_CONFIGW *>(data);
    win(QueryServiceConfigW(live.svcHandle, cfg, sizeof(data), &size));
    wstring path = L"\"" + root + L"\\Guard.exe\" service";
    if (cfg->dwStartType != SERVICE_AUTO_START || cfg->dwServiceType != SERVICE_WIN32_OWN_PROCESS ||
        !cfg->lpBinaryPathName || _wcsicmp(cfg->lpBinaryPathName, path.c_str()) || !cfg->lpServiceStartName ||
        _wcsicmp(cfg->lpServiceStartName, L"LocalSystem"))
        throw DWORD(ERROR_INVALID_STATE);

    // See policy(): one unconditional deny at the start of each ALE layer,
    // followed by four IPv4 / eight IPv6 rules per layer, then both forwards.
    auto check = [&](int index, const GUID &layer) {
        GUID k = key(index);
        FWPM_FILTER0 *rule = nullptr;
        require(FwpmFilterGetByKey0(engine, &k, &rule));
        bool valid = persistentBlock(*rule, layer);
        FwpmFreeMemory0((void **)&rule);
        if (!valid)
            throw DWORD(ERROR_INVALID_STATE);
    };
    check(1, layers[0]);
    check(5, layers[1]);
    check(13, layers[2]);
    check(17, layers[3]);
    check(25, FWPM_LAYER_IPFORWARD_V4);
    check(26, FWPM_LAYER_IPFORWARD_V6);
}

static void upgradeService(wstring_view command)
{
    Engine engine;
    Service live;
    checkUpgrade(live, engine.h);
    SERVICE_STATUS_PROCESS state{};
    DWORD size = 0;
    // A failed start may return while the SCM is still finishing a transition.
    for (int retry = 0;; ++retry)
    {
        win(QueryServiceStatusEx(live.svcHandle, SC_STATUS_PROCESS_INFO, reinterpret_cast<BYTE *>(&state),
                                 sizeof(state), &size));
        if (state.dwCurrentState != SERVICE_START_PENDING && state.dwCurrentState != SERVICE_STOP_PENDING)
            break;
        if (retry >= 100)
            throw DWORD(ERROR_TIMEOUT);
        Sleep(100);
    }
    checkUpgrade(live, engine.h);
    if (command == L"upgrade-check")
    {
        if (state.dwCurrentState != SERVICE_RUNNING)
            throw DWORD(ERROR_SERVICE_NOT_ACTIVE);
        // Validate the new condition types before interrupting a working
        // router. Use separate keys and abort even on a successful preflight.
        auto subnets = lanSubnets();
        Tx preflight(engine.h);
        addLanFilters(engine.h, subnets, 1000000);
        return;
    }
    if (command == L"upgrade-start")
    {
        if (state.dwCurrentState == SERVICE_STOPPED)
        {
            const wchar_t *args[] = {L"upgrade"};
            win(StartServiceW(live.svcHandle, 1, args));
        }
        else if (state.dwCurrentState != SERVICE_RUNNING)
            throw DWORD(ERROR_INVALID_STATE);
        return;
    }
    if (command != L"upgrade-stop")
        throw DWORD(ERROR_INVALID_PARAMETER);
    if (state.dwCurrentState == SERVICE_STOPPED)
        return;
    if (state.dwCurrentState != SERVICE_RUNNING || !state.dwProcessId)
        throw DWORD(ERROR_INVALID_STATE);
    Handle process(OpenProcess(SYNCHRONIZE, FALSE, state.dwProcessId));
    win(process.h != nullptr);
    live.command(SERVICE_CONTROL_STOP);
    if (WaitForSingleObject(process.h, 18000) != WAIT_OBJECT_0 || live.state() != SERVICE_STOPPED)
        throw DWORD(ERROR_TIMEOUT);
    checkUpgrade(live, engine.h);
}
