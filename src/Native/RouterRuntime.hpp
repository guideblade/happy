#pragma once

// Shared implementation for the two single-translation-unit Windows services.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#define _WIN32_WINNT 0x0A00
#include <winsock2.h>
#include <ws2tcpip.h>
#include <windows.h>
#include <initguid.h>
#include <fwpmu.h>
#include <iphlpapi.h>
#include <netioapi.h>
#include <wincrypt.h>
#include <shellapi.h>
#include <shlobj.h>
#include <knownfolders.h>
#include <string>
#include <string_view>
#include <vector>
#include <atomic>
#include <initializer_list>
#include <algorithm>
#include <thread>
#pragma comment(lib, "fwpuclnt")
#pragma comment(lib, "advapi32")
#pragma comment(lib, "iphlpapi")
#pragma comment(lib, "crypt32")
#pragma comment(lib, "shell32")
#pragma comment(lib, "user32")
#pragma comment(lib, "ole32")
using namespace std;
constexpr wchar_t svc[] = L"RouteLockRouter";
constexpr GUID sub = {0xb121bc02, 0xd352, 0x4ca3, {0x82, 0x31, 0xc0, 0x4f, 0x61, 0xd8, 0x11, 0x4c}};
constexpr int TRIAL = 120;
wstring root, core;
void require(DWORD code)
{
    if (code)
        throw code;
}

void win(BOOL ok)
{
    if (!ok)
        throw GetLastError();
}

struct Handle
{
    HANDLE h = nullptr;
    explicit Handle(HANDLE value = nullptr) : h(value) {}
    Handle(const Handle &) = delete;
    ~Handle()
    {
        reset();
    }
    void reset(HANDLE v = nullptr)
    {
        if (h && h != INVALID_HANDLE_VALUE)
            CloseHandle(h);
        h = v;
    }
};
struct Engine
{
    HANDLE h = nullptr;
    explicit Engine(bool dynamic = false)
    {
        FWPM_SESSION0 s{};
        s.txnWaitTimeoutInMSec = 8000;
        if (dynamic)
            s.flags = FWPM_SESSION_FLAG_DYNAMIC;
        require(FwpmEngineOpen0(nullptr, RPC_C_AUTHN_WINNT, nullptr, &s, &h));
    }
    ~Engine()
    {
        if (h)
            FwpmEngineClose0(h);
    }
};
struct Tx
{
    HANDLE h;
    explicit Tx(HANDLE x) : h(x)
    {
        require(FwpmTransactionBegin0(h, 0));
    }
    void commit()
    {
        require(FwpmTransactionCommit0(h));
        h = nullptr;
    }
    ~Tx()
    {
        if (h)
            FwpmTransactionAbort0(h);
    }
};
GUID key(int n)
{
    GUID k = sub;
    k.Data1 += n;
    return k;
}

void ensureLayer(HANDLE h)
{
    FWPM_SUBLAYER0 s{};
    s.subLayerKey = sub;
    s.displayData.name = (wchar_t *)L"RouteLock isolation";
    s.flags = FWPM_SUBLAYER_FLAG_PERSISTENT;
    s.weight = 0xfffe;
    DWORD r = FwpmSubLayerAdd0(h, &s, nullptr);
    if (r != FWP_E_ALREADY_EXISTS)
        require(r);
}

using Cond = FWPM_FILTER_CONDITION0;
Cond cond(GUID k, FWP_DATA_TYPE t, UINT64 n, FWP_MATCH_TYPE m = FWP_MATCH_EQUAL)
{
    Cond c{};
    c.fieldKey = k;
    c.matchType = m;
    c.conditionValue.type = t;
    if (t == FWP_UINT8)
        c.conditionValue.uint8 = (UINT8)n;
    else if (t == FWP_UINT16)
        c.conditionValue.uint16 = (UINT16)n;
    else if (t == FWP_UINT32)
        c.conditionValue.uint32 = (UINT32)n;
    else if (t == FWP_UINT64)
        c.conditionValue.uint64 = (UINT64 *)n;
    else
        c.conditionValue.byteBlob = (FWP_BYTE_BLOB *)n;
    return c;
}

void filter(HANDLE h, int id, const GUID &layer, DWORD flags, bool allow, initializer_list<Cond> c = {})
{
    FWPM_FILTER0 f{};
    f.filterKey = key(id);
    f.subLayerKey = sub;
    f.layerKey = layer;
    f.flags = flags;
    f.displayData.name = (wchar_t *)(allow ? L"RouteLock exception" : L"RouteLock default deny");
    f.action.type = allow ? FWP_ACTION_PERMIT : FWP_ACTION_BLOCK;
    f.weight.type = FWP_UINT8;
    f.weight.uint8 = allow ? 14 : 1;
    f.numFilterConditions = (UINT32)c.size();
    f.filterCondition = (Cond *)c.begin();
    require(FwpmFilterAdd0(h, &f, nullptr, nullptr));
}

struct AppId
{
    FWP_BYTE_BLOB *v = nullptr;
    explicit AppId(wstring path)
    {
        require(FwpmGetAppIdFromFileName0(path.c_str(), &v));
    }
    ~AppId()
    {
        if (v)
            FwpmFreeMemory0((void **)&v);
    }
    Cond match()
    {
        return cond(FWPM_CONDITION_ALE_APP_ID, FWP_BYTE_BLOB_TYPE, (UINT64)v);
    }
};
const GUID layers[] = {FWPM_LAYER_ALE_AUTH_CONNECT_V4, FWPM_LAYER_ALE_AUTH_CONNECT_V6,
                       FWPM_LAYER_ALE_AUTH_RECV_ACCEPT_V4, FWPM_LAYER_ALE_AUTH_RECV_ACCEPT_V6};
void policy(HANDLE h, bool permanent)
{
    int i = permanent ? 1 : 150;
    DWORD flags = permanent ? FWPM_FILTER_FLAG_PERSISTENT : 0;
    AppId app(core);
    wchar_t sys[MAX_PATH]{};
    GetSystemDirectoryW(sys, MAX_PATH);
    AppId dhcp(wstring(sys) + L"\\svchost.exe");
    for (int n = 0; n < 4; n++)
    {
        bool v6 = n % 2 != 0;
        auto l = layers[n];
        filter(h, i++, l, flags, false);
        filter(h, i++, l, flags, true,
               {cond(FWPM_CONDITION_FLAGS, FWP_UINT32, FWP_CONDITION_FLAG_IS_LOOPBACK,
                     FWP_MATCH_FLAGS_ALL_SET)});
        filter(h, i++, l, flags, true, {app.match()});
        filter(h, i++, l, flags, true,
               {dhcp.match(), cond(FWPM_CONDITION_IP_PROTOCOL, FWP_UINT8, IPPROTO_UDP),
                cond(FWPM_CONDITION_IP_LOCAL_PORT, FWP_UINT16, v6 ? 546 : 68),
                cond(FWPM_CONDITION_IP_REMOTE_PORT, FWP_UINT16, v6 ? 547 : 67)});
        if (v6)
            for (int type = 133; type <= 136; type++)
                filter(h, i++, l, flags, true,
                       {cond(FWPM_CONDITION_IP_PROTOCOL, FWP_UINT8, IPPROTO_ICMPV6),
                        cond(FWPM_CONDITION_ICMP_TYPE, FWP_UINT16, type)});
    }
    for (auto l : {FWPM_LAYER_IPFORWARD_V4, FWPM_LAYER_IPFORWARD_V6})
        filter(h, i++, l, flags, false);
    if (permanent)
    {
        i = 80;
        for (auto l : layers)
            filter(h, i++, l, FWPM_FILTER_FLAG_BOOTTIME, false);
        for (auto l : {FWPM_LAYER_IPFORWARD_V4, FWPM_LAYER_IPFORWARD_V6})
            filter(h, i++, l, FWPM_FILTER_FLAG_BOOTTIME, false);
    }
}

void removeOne(HANDLE h, int n)
{
    GUID k = key(n);
    DWORD r = FwpmFilterDeleteByKey0(h, &k);
    if (r != FWP_E_FILTER_NOT_FOUND)
        require(r);
}

bool armed(HANDLE h)
{
    GUID k = key(1);
    FWPM_FILTER0 *p = nullptr;
    DWORD r = FwpmFilterGetByKey0(h, &k, &p);
    if (r == FWP_E_FILTER_NOT_FOUND)
        return false;
    require(r);
    bool ok = IsEqualGUID(p->subLayerKey, sub) && p->action.type == FWP_ACTION_BLOCK;
    FwpmFreeMemory0((void **)&p);
    if (!ok)
        throw DWORD(ERROR_INVALID_DATA);
    return true;
}

void clearPolicy()
{
    Engine e;
    Tx tx(e.h);
    for (int i = 1; i <= 90; i++)
        removeOne(e.h, i);
    DWORD r = FwpmSubLayerDeleteByKey0(e.h, &sub);
    if (r != FWP_E_SUBLAYER_NOT_FOUND && r != FWP_E_IN_USE)
        require(r);
    tx.commit();
}

#include "Lan.hpp"
#include "LanRoutes.hpp"

struct Tunnel
{
    HANDLE h;
    UINT64 luid = 0;
    vector<LanSubnet> lan;
    LanRoutes routes;
    int lanEnd = firstLanFilter;
    ULONGLONG nextLanCheck = 0;

    void replace(UINT64 id, const vector<LanSubnet> &subnets)
    {
        Tx t(h);
        if (id != luid)
            for (int n = 0; n < 4; n++)
            {
                if (luid)
                    removeOne(h, 201 + n);
                if (id)
                    filter(h, 201 + n, layers[n], 0, true,
                           {cond(FWPM_CONDITION_IP_LOCAL_INTERFACE, FWP_UINT64, (UINT64)&id)});
            }
        int nextEnd = lanEnd;
        if (lan != subnets)
        {
            for (int i = firstLanFilter; i < lanEnd; ++i)
                removeOne(h, i);
            nextEnd = addLanFilters(h, subnets);
        }
        t.commit();
        lanEnd = nextEnd;
    }
    void set(UINT64 id)
    {
        auto now = GetTickCount64();
        if (id == luid && (!id || now < nextLanCheck))
            return;
        // The physical adapter or its prefix may change while the TUN stays up.
        auto subnets = id ? lanSubnets() : vector<LanSubnet>{};
        routes.sync(id, subnets);
        nextLanCheck = now + 2000;
        if (id == luid && lan == subnets)
            return;
        try
        {
            replace(id, subnets);
        }
        catch (DWORD)
        {
            if (subnets.empty())
                throw;
            // The failed transaction rolled back. Remove any stale exceptions
            // and keep the tunnel usable even if WFP rejected a LAN permit.
            subnets.clear();
            replace(id, subnets);
            nextLanCheck = now + 30000;
        }
        luid = id;
        lan = move(subnets);
    }
    bool refresh()
    {
        NET_LUID l{};
        MIB_IF_ROW2 row{};
        if (ConvertInterfaceAliasToLuid(L"RouteLock", &l) == NO_ERROR)
        {
            row.InterfaceLuid = l;
            if (GetIfEntry2(&row) == NO_ERROR && row.OperStatus == IfOperStatusUp &&
                row.Type == IF_TYPE_PROP_VIRTUAL && !row.InterfaceAndOperStatusFlags.HardwareInterface)
            {
                set(l.Value);
                return true;
            }
        }
        set(0);
        return false;
    }
};
bool publishState(const string &s)
{
    string text = s + "\n";
    wstring name = root + L"\\status.txt";
    Handle file(CreateFileW((name + L".tmp").c_str(), GENERIC_WRITE, FILE_SHARE_READ, nullptr, CREATE_ALWAYS,
                            FILE_ATTRIBUTE_NORMAL, nullptr));
    if (file.h == INVALID_HANDLE_VALUE)
        return false;
    DWORD n = 0;
    if (!WriteFile(file.h, text.data(), (DWORD)text.size(), &n, nullptr) || n != text.size())
        return false;
    file.reset();
    return MoveFileExW((name + L".tmp").c_str(), name.c_str(),
                       MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH) != 0;
}

void writeState(const string &s)
{
    for (int attempt = 0; attempt < 4; ++attempt)
    {
        if (publishState(s))
            return;
        Sleep(50);
    }
    OutputDebugStringW(L"Happy could not publish router status.\n");
}

struct Secret
{
    DATA_BLOB data{};
    explicit Secret(wstring path)
    {
        Handle f(CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_DELETE, nullptr,
                             OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr));
        win(f.h != INVALID_HANDLE_VALUE);
        DWORD size = GetFileSize(f.h, nullptr);
        if (!size || size > 16000000)
            throw DWORD(ERROR_INVALID_DATA);
        vector<BYTE> b(size);
        DWORD n = 0;
        win(ReadFile(f.h, b.data(), size, &n, nullptr));
        DATA_BLOB in{n, b.data()};
        win(CryptUnprotectData(&in, nullptr, nullptr, nullptr, nullptr, CRYPTPROTECT_UI_FORBIDDEN, &data));
    }
    ~Secret()
    {
        if (data.pbData)
        {
            SecureZeroMemory(data.pbData, data.cbData);
            LocalFree(data.pbData);
        }
    }
};
#include "TrafficLog.hpp"
// Only numeric totals enter the status file. Discard even partial logs on restart.
struct Counters
{
    atomic<unsigned> stale = 0, dns = 0, denied = 0, reset = 0, timeout = 0;
    char line[4096]{};
    size_t used = 0;
    bool truncated = false;
    void clear()
    {
        SecureZeroMemory(line, used);
        used = 0;
        truncated = false;
    }
    ~Counters()
    {
        clear();
    }
    void add(string_view bytes, TrafficPipe *viewer = nullptr)
    {
        for (char c : bytes)
        {
            if (c != '\n')
            {
                if (used < sizeof(line))
                    line[used++] = c;
                else
                    truncated = true;
                continue;
            }
            if (used && line[used - 1] == '\r')
                --used;
            string_view message(line, used);
            if (message.starts_with("HAPPY2\t") || message.starts_with("INFO[") ||
                message.starts_with("DEBUG[") || message.starts_with("WARN["))
            {
                if (viewer && !truncated)
                    viewer->observe(message);
                clear();
                continue;
            }
            for (size_t i = 0; i < used; ++i)
                if (line[i] >= 'A' && line[i] <= 'Z')
                    line[i] += 'a' - 'A';
            auto has = [&](string_view part) { return message.find(part) != string_view::npos; };
            if (has("missing fakeip record"))
                ++stale;
            else if (has("permission denied") || has("forbidden by its access permissions") ||
                     has("access is denied"))
                ++denied;
            else if (has("dns:") || has("lookup ") || has("resolve domain") || has("exchange failed"))
                ++dns;
            else if (has("reset by peer") || has("forcibly closed"))
                ++reset;
            else if (has("timed out") || has("timeout") || has("deadline exceeded"))
                ++timeout;
            clear();
        }
    }
    string summary() const
    {
        return " " + to_string(stale) + " " + to_string(dns) + " " + to_string(denied) + " " +
               to_string(reset) + " " + to_string(timeout);
    }
};
struct Child
{
    Handle job, process, helper, errors;
    string revision, generation;
    Counters counts;
    jthread reader;
    bool exited() const
    {
        return (process.h && WaitForSingleObject(process.h, 0) != WAIT_TIMEOUT) ||
               (helper.h && WaitForSingleObject(helper.h, 0) != WAIT_TIMEOUT);
    }
    void drain(TrafficPipe *viewer = nullptr)
    {
        if (!errors.h)
            return;
        char data[4096];
        DWORD available = 0, n = 0;
        // Bounded work so a noisy engine cannot postpone trial expiry or shutdown.
        for (int i = 0; i < 64; i++)
        {
            if (!PeekNamedPipe(errors.h, nullptr, 0, nullptr, &available, nullptr) || !available)
                break;
            if (!ReadFile(errors.h, data, min<DWORD>(sizeof(data), available), &n, nullptr) || !n)
                break;
            counts.add(string_view(data, n), viewer);
            SecureZeroMemory(data, n);
        }
    }
    void stop()
    {
        reader = {};
        job.reset();
        if (process.h)
            WaitForSingleObject(process.h, 4000);
        process.reset();
        if (helper.h)
            WaitForSingleObject(helper.h, 4000);
        helper.reset();
        drain();
        errors.reset();
        counts.clear();
    }
    ~Child()
    {
        stop();
    }
    void start(bool paused)
    {
        Secret data(root + L"\\Private\\config.bin");
        launch(string_view((char *)data.data.pbData, data.data.cbData), paused);
    }
    void launch(string_view s, bool paused)
    {
        stop();
        auto line = s.find('\n');
        auto second = s.find('\n', line + 1);
        if (line != 16 || second == string_view::npos)
            throw DWORD(ERROR_INVALID_DATA);
        auto third = s.find('\n', second + 1);
        revision = s.substr(0, line);
        GUID id{};
        if (FAILED(CoCreateGuid(&id)))
            throw DWORD(ERROR_GEN_FAILURE);
        constexpr char hex[] = "0123456789ABCDEF";
        generation.clear();
        auto raw = reinterpret_cast<const unsigned char *>(&id);
        for (size_t i = 0; i < sizeof(id); ++i)
        {
            generation += hex[raw[i] >> 4];
            generation += hex[raw[i] & 15];
        }
        auto json = paused ? s.substr(second + 1, third - second - 1) : s.substr(line + 1, second - line - 1);
        auto compat = third == string_view::npos || paused ? string_view{} : s.substr(third + 1);
        job.reset(CreateJobObjectW(nullptr, nullptr));
        win(job.h != nullptr);
        JOBOBJECT_EXTENDED_LIMIT_INFORMATION lim{};
        lim.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
        win(SetInformationJobObject(job.h, JobObjectExtendedLimitInformation, &lim, sizeof(lim)));
        if (!compat.empty())
        {
            spawn(helper, root + L"\\Private\\xray.exe", L" run -format json -c stdin:", compat, false);
            if (WaitForSingleObject(helper.h, 250) != WAIT_TIMEOUT)
                throw DWORD(ERROR_PROCESS_ABORTED);
        }
        spawn(process, core, L" run --disable-color -c stdin", json, true);
        // Drain independently of the service's 200ms watchdog tick. A burst of
        // decision messages must not make the tunnel wait for a UI reader.
        reader = jthread([this, paused](stop_token stop) {
            TrafficPipe viewer;
            viewer.open(revision, paused, generation);
            while (!stop.stop_requested())
            {
                viewer.poll();
                drain(&viewer);
                Sleep(15);
            }
        });
    }
    void spawn(Handle &child, const wstring &program, const wstring &args, string_view json, bool monitor)
    {
        SECURITY_ATTRIBUTES sa{sizeof(sa), nullptr, TRUE};
        Handle rd, wr;
        win(CreatePipe(&rd.h, &wr.h, &sa, 0));
        win(SetHandleInformation(wr.h, HANDLE_FLAG_INHERIT, 0));
        Handle logger;
        if (monitor)
        {
            win(CreatePipe(&errors.h, &logger.h, &sa, 262144));
            win(SetHandleInformation(errors.h, HANDLE_FLAG_INHERIT, 0));
        }
        else
        {
            logger.reset(CreateFileW(L"NUL", GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, &sa,
                                     OPEN_EXISTING, 0, nullptr));
            win(logger.h != INVALID_HANDLE_VALUE);
        }
        STARTUPINFOW si{};
        si.cb = sizeof(si);
        si.dwFlags = STARTF_USESTDHANDLES;
        si.hStdInput = rd.h;
        si.hStdOutput = si.hStdError = logger.h;
        PROCESS_INFORMATION pi{};
        wstring cmd = L"\"" + program + L"\"" + args;
        win(CreateProcessW(program.c_str(), cmd.data(), nullptr, nullptr, TRUE,
                           CREATE_NO_WINDOW | CREATE_SUSPENDED, nullptr, (root + L"\\Private").c_str(), &si,
                           &pi));
        child.reset(pi.hProcess);
        Handle thread(pi.hThread);
        if (!AssignProcessToJobObject(job.h, child.h))
        {
            auto err = GetLastError();
            TerminateProcess(child.h, 1);
            throw err;
        }
        win(ResumeThread(thread.h) != DWORD(-1));
        rd.reset();
        DWORD n = 0;
        win(WriteFile(wr.h, json.data(), (DWORD)json.size(), &n, nullptr));
        win(n == json.size());
    }
};
struct Service
{
    SC_HANDLE scm = nullptr, svcHandle = nullptr;
    explicit Service(bool create = false)
    {
        scm = OpenSCManagerW(nullptr, nullptr, SC_MANAGER_CONNECT | (create ? SC_MANAGER_CREATE_SERVICE : 0));
        win(scm != nullptr);
        svcHandle = OpenServiceW(scm, svc,
                                 SERVICE_START | SERVICE_STOP | SERVICE_QUERY_STATUS | SERVICE_CHANGE_CONFIG |
                                     SERVICE_USER_DEFINED_CONTROL | DELETE | SERVICE_QUERY_CONFIG);
        if (!svcHandle && GetLastError() == ERROR_SERVICE_DOES_NOT_EXIST && create)
        {
            wstring bin = L"\"" + root + L"\\Guard.exe\" service";
            svcHandle = CreateServiceW(scm, svc, L"RouteLock Router", SERVICE_ALL_ACCESS,
                                       SERVICE_WIN32_OWN_PROCESS, SERVICE_DEMAND_START, SERVICE_ERROR_NORMAL,
                                       bin.c_str(), nullptr, nullptr, L"BFE\0Tcpip\0", nullptr, nullptr);
            win(svcHandle != nullptr);
        }
        else if (!svcHandle && GetLastError() != ERROR_SERVICE_DOES_NOT_EXIST)
            throw GetLastError();
    }
    ~Service()
    {
        if (svcHandle)
            CloseServiceHandle(svcHandle);
        if (scm)
            CloseServiceHandle(scm);
    }
    void mode(DWORD type)
    {
        win(ChangeServiceConfigW(svcHandle, SERVICE_NO_CHANGE, type, SERVICE_NO_CHANGE, nullptr, nullptr,
                                 nullptr, nullptr, nullptr, nullptr, nullptr));
    }
    DWORD state()
    {
        SERVICE_STATUS s{};
        win(QueryServiceStatus(svcHandle, &s));
        return s.dwCurrentState;
    }
    void command(DWORD cmd)
    {
        SERVICE_STATUS s{};
        win(ControlService(svcHandle, cmd, &s));
    }
};
SERVICE_STATUS_HANDLE statusHandle;
SERVICE_STATUS statSvc{SERVICE_WIN32_OWN_PROCESS, SERVICE_START_PENDING, 0, NO_ERROR, 0, 0, 20000};
atomic<bool> done = false, keep = false, reload = false;
void WINAPI control(DWORD code)
{
    switch (code)
    {
    case SERVICE_CONTROL_STOP:
    case SERVICE_CONTROL_SHUTDOWN:
        done = true;
        break;
    case 128:
        keep = true;
        break;
    case 129:
        reload = true;
        break;
    }
}

void report(DWORD state)
{
    statSvc.dwCurrentState = state;
    statSvc.dwControlsAccepted = state == SERVICE_RUNNING ? SERVICE_ACCEPT_STOP | SERVICE_ACCEPT_SHUTDOWN : 0;
    SetServiceStatus(statusHandle, &statSvc);
}

bool exists(wstring f)
{
    return GetFileAttributesW(f.c_str()) != INVALID_FILE_ATTRIBUTES;
}

struct TrialWindow
{
    ULONGLONG deadline;
    unsigned failures = 0;
    explicit TrialWindow(ULONGLONG start) : deadline(start + 1000 * TRIAL) {}
    bool expired(ULONGLONG now) const
    {
        return now >= deadline || failures >= 2;
    }
    void failed()
    {
        ++failures;
    }
};

void work(bool trial)
{
    win(SetEnvironmentVariableW(L"HAPPY_DECISIONS", L"2"));
    Engine stored;
    bool active = armed(stored.h);
    if (active == trial)
        throw DWORD(ERROR_INVALID_STATE);
    ensureLayer(stored.h);
    Engine dyn(true);
    if (trial)
    {
        {
            Tx t(stored.h);
            policy(stored.h, true);
        } // Roll back the persistent preflight.
        Tx t(dyn.h);
        policy(dyn.h, false);
        t.commit();
    }
    Tunnel tun{dyn.h};
    Child child;
    TrialWindow window(GetTickCount64());
    auto end = window.deadline;
    auto paused = [&]() { return exists(root + L"\\Private\\pause"); };
    bool pause = paused();
    report(SERVICE_RUNNING);
    ULONGLONG next = 0, last = 0, sequence = 0;
    while (!done)
    {
        auto now = GetTickCount64();
        if (!active && window.expired(now))
            break;
        if (reload.exchange(false))
        {
            tun.set(0);
            child.stop();
            pause = paused();
            next = 0;
        }
        if (child.exited())
        {
            window.failed();
            tun.set(0);
            child.stop();
            next = now + 1500;
        }
        if (!child.process.h && now >= next)
        {
            if (!active && window.expired(GetTickCount64()))
                break;
            try
            {
                child.start(pause);
                sequence = 0;
                last = 0;
            }
            catch (DWORD err)
            {
                window.failed();
                child.stop();
                next = now + 3000;
                writeState("ERROR " + to_string(err));
            }
        }
        bool up = child.process.h && tun.refresh();
        now = GetTickCount64();
        if (!active && window.expired(now))
            break;
        if (keep.exchange(false) && !active && up && !pause && now < end)
        {
            Service live;
            live.mode(SERVICE_AUTO_START);
            try
            {
                Tx t(stored.h);
                policy(stored.h, true);
                t.commit();
                active = true;
                SC_ACTION actions[] = {
                    {SC_ACTION_RESTART, 2000}, {SC_ACTION_RESTART, 5000}, {SC_ACTION_RESTART, 10000}};
                SERVICE_FAILURE_ACTIONSW recover{3600, nullptr, nullptr, 3, actions};
                ChangeServiceConfig2W(live.svcHandle, SERVICE_CONFIG_FAILURE_ACTIONS, &recover);
            }
            catch (...)
            {
                live.mode(SERVICE_DEMAND_START);
                throw;
            }
        }
        if (child.process.h && now - last > 900)
        {
            writeState(string(active ? "ON" : "TRIAL") + " " + (up ? (pause ? "DIRECT" : "READY") : "WAIT") +
                       " " + (active ? "0" : to_string((end - now + 999) / 1000)) + " " + child.revision +
                       child.counts.summary() + " " + child.generation + " " + to_string(++sequence));
            last = now;
        }
        Sleep(200);
    }
    report(SERVICE_STOP_PENDING);
    tun.set(0);
    child.stop();
    writeState(active ? "SEALED" : "OFF");
}

void WINAPI mainSvc(DWORD n, LPWSTR *args)
{
    statusHandle = RegisterServiceCtrlHandlerW(svc, control);
    if (!statusHandle)
        return;
    report(SERVICE_START_PENDING);
    try
    {
        if (n < 2 || wstring_view(args[1]) != L"upgrade")
        {
            auto journal = root + L"\\Private\\router-upgrade.json";
            if (GetFileAttributesW(journal.c_str()) != INVALID_FILE_ATTRIBUTES ||
                GetLastError() != ERROR_FILE_NOT_FOUND)
                throw DWORD(7210); // Interrupted update, elevated recovery required.
        }
        work(n > 1 && wstring(args[1]) == L"trial");
    }
    catch (DWORD err)
    {
        writeState("ERROR " + to_string(err));
        statSvc.dwWin32ExitCode = ERROR_SERVICE_SPECIFIC_ERROR;
        statSvc.dwServiceSpecificExitCode = err;
    }
    catch (...)
    {
        writeState("ERROR 1");
        statSvc.dwWin32ExitCode = ERROR_SERVICE_SPECIFIC_ERROR;
    }
    report(SERVICE_STOPPED);
}

void rescue()
{
    Service live;
    if (live.svcHandle)
    {
        live.mode(SERVICE_DEMAND_START);
        if (live.state() != SERVICE_STOPPED)
        {
            if (live.state() == SERVICE_RUNNING)
                live.command(SERVICE_CONTROL_STOP);
            for (int i = 0; i < 120 && live.state() != SERVICE_STOPPED; i++)
                Sleep(125);
            if (live.state() != SERVICE_STOPPED)
                throw DWORD(ERROR_TIMEOUT);
        }
    }
    clearPolicy();
    writeState("OFF");
}
