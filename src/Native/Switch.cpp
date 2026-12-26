// The command interface accepts a fixed verb and a revision or a one-use
// digest. Only the protected rule worker can process a rule update.
#include "RouterRuntime.hpp"
#include <sddl.h>

namespace
{
constexpr wchar_t switchName[] = L"RouteLockSwitch";
constexpr DWORD controlAccess = SERVICE_START | SERVICE_QUERY_STATUS;
constexpr DWORD revisionMismatch = ERROR_REVISION_MISMATCH;
struct ScHandle
{
    SC_HANDLE h;
    explicit ScHandle(SC_HANDLE value) : h(value)
    {
        win(h != nullptr);
    }
    ScHandle(const ScHandle &) = delete;
    ~ScHandle()
    {
        CloseServiceHandle(h);
    }
};
struct LocalBuffer
{
    void *p = nullptr;
    ~LocalBuffer()
    {
        if (p)
            LocalFree(p);
    }
};
bool valid(wstring_view verb, wstring_view hash)
{
    if (verb == L"off")
        return hash == L"-";
    if (verb == L"rules")
        return hash.size() == 64 && hash.find_first_not_of(L"0123456789ABCDEF") == wstring_view::npos;
    return (verb == L"on" || verb == L"pause" || verb == L"resume" || verb == L"verify") &&
           hash.size() == 16 && hash.find_first_not_of(L"0123456789ABCDEF") == wstring_view::npos;
}

void standardPath(const wstring &path)
{
    DWORD flags = GetFileAttributesW(path.c_str());
    if (flags == INVALID_FILE_ATTRIBUTES)
        throw GetLastError();
    if (flags & FILE_ATTRIBUTE_REPARSE_POINT)
        throw DWORD(ERROR_BAD_PATHNAME);
}

void checkConfig(const wstring &rev)
{
    auto folder = root + L"\\Private", file = folder + L"\\config.bin";
    standardPath(root);
    standardPath(folder);
    standardPath(file);
    standardPath(core);
    Secret b(file);
    string_view text((const char *)b.data.pbData, b.data.cbData);
    if (text.size() < 20 || text[16] != '\n' || !equal(rev.begin(), rev.end(), text.begin()) ||
        text.find('\n', 17) == string_view::npos)
        throw revisionMismatch;
}

void pauseMarker(bool pause)
{
    auto file = root + L"\\Private\\pause";
    if (pause)
    {
        Handle target(
            CreateFileW(file.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_NEW, FILE_ATTRIBUTE_NORMAL, nullptr));
        if (target.h == INVALID_HANDLE_VALUE)
        {
            auto err = GetLastError();
            if (err != ERROR_FILE_EXISTS)
                throw err;
            standardPath(file);
        }
    }
    else if (!DeleteFileW(file.c_str()))
    {
        auto err = GetLastError();
        if (err != ERROR_FILE_NOT_FOUND)
            throw err;
    }
}

void turnOn(Service &live, Engine &engine)
{
    bool locked = armed(engine.h);
    if (live.state() != SERVICE_STOPPED)
        throw DWORD(ERROR_SERVICE_ALREADY_RUNNING);
    pauseMarker(false);
    // Establish persistent protection before the first router connection.
    // A failed launch after commit must leave the machine sealed.
    if (!locked)
    {
        ensureLayer(engine.h);
        SC_ACTION actions[] = {
            {SC_ACTION_RESTART, 2000}, {SC_ACTION_RESTART, 5000}, {SC_ACTION_RESTART, 10000}};
        SERVICE_FAILURE_ACTIONSW recovery{3600, nullptr, nullptr, 3, actions};
        win(ChangeServiceConfig2W(live.svcHandle, SERVICE_CONFIG_FAILURE_ACTIONS, &recovery));
        live.mode(SERVICE_AUTO_START);
        try
        {
            Tx t(engine.h);
            policy(engine.h, true);
            t.commit();
        }
        catch (...)
        {
            live.mode(SERVICE_DEMAND_START);
            throw;
        }
    }
    writeState("SEALED");
    win(StartServiceW(live.svcHandle, 0, nullptr));
    for (int i = 0; i < 120; i++)
    {
        DWORD state = live.state();
        if (state == SERVICE_RUNNING)
            return;
        if (state == SERVICE_STOPPED)
            throw DWORD(ERROR_SERVICE_NOT_ACTIVE);
        Sleep(100);
    }
    throw DWORD(ERROR_TIMEOUT);
}

void ruleWorker(const wstring &digest)
{
    auto folder = root + L"\\Private", path = folder + L"\\RuleHost.exe";
    standardPath(root);
    standardPath(folder);
    standardPath(path);
    standardPath(folder + L"\\rules.scope");
    standardPath(root + L"\\rules.ready");
    wstring line = L"\"" + path + L"\" " + digest;
    STARTUPINFOW start{};
    start.cb = sizeof(start);
    PROCESS_INFORMATION pi{};
    win(CreateProcessW(path.c_str(), line.data(), nullptr, nullptr, FALSE, CREATE_NO_WINDOW, nullptr,
                       folder.c_str(), &start, &pi));
    Handle child(pi.hProcess), thread(pi.hThread);
    // Let the worker complete rollback even if its caller exits.
    if (WaitForSingleObject(child.h, INFINITE) != WAIT_OBJECT_0)
        throw DWORD(ERROR_GEN_FAILURE);
    DWORD result = 0;
    win(GetExitCodeProcess(child.h, &result));
    require(result);
}

void execute(const wstring &verb, const wstring &rev)
{
    if (!valid(verb, rev))
        throw DWORD(ERROR_INVALID_PARAMETER);
    if (verb != L"off" && verb != L"verify")
    {
        auto journal = root + L"\\Private\\router-upgrade.json";
        if (GetFileAttributesW(journal.c_str()) != INVALID_FILE_ATTRIBUTES ||
            GetLastError() != ERROR_FILE_NOT_FOUND)
            throw DWORD(7210); // Interrupted update, elevated recovery required.
    }
    if (verb == L"on" || verb == L"rules")
    {
        // A disconnected install may have stopped before publishing the reviewed
        // plan. Older controllers can still ask for a previous config.bin.
        WIN32_FILE_ATTRIBUTE_DATA marker{};
        if (!GetFileAttributesExW((root + L"\\ready.txt").c_str(), GetFileExInfoStandard, &marker) ||
            (marker.dwFileAttributes & (FILE_ATTRIBUTE_DIRECTORY | FILE_ATTRIBUTE_REPARSE_POINT)) ||
            (!marker.nFileSizeLow && !marker.nFileSizeHigh))
            throw(verb == L"rules" ? DWORD(7201) : revisionMismatch); // Ask for full approval.
    }
    if (verb == L"rules")
    {
        ruleWorker(rev);
        return;
    }
    if (verb == L"off")
    {
        rescue();
        return;
    }
    checkConfig(rev);
    Service live;
    if (!live.svcHandle)
        throw DWORD(ERROR_SERVICE_DOES_NOT_EXIST);
    if (verb == L"verify")
    {
        live.state();
        return;
    }
    Engine engine;
    if (verb == L"on")
    {
        turnOn(live, engine);
        return;
    }
    if (live.state() != SERVICE_RUNNING || !armed(engine.h))
        throw DWORD(ERROR_INVALID_STATE);
    bool previous = exists(root + L"\\Private\\pause");
    if (previous == (verb == L"pause"))
        return;
    pauseMarker(!previous);
    try
    {
        live.command(129);
    }
    catch (...)
    {
        pauseMarker(previous);
        throw;
    }
}

void WINAPI noControl(DWORD) {}
void WINAPI switchMain(DWORD argc, LPWSTR *argv)
{
    auto handle = RegisterServiceCtrlHandlerW(switchName, noControl);
    if (!handle)
        return;
    SERVICE_STATUS st{SERVICE_WIN32_OWN_PROCESS, SERVICE_RUNNING, 0, NO_ERROR, 0, 0, 0};
    if (!SetServiceStatus(handle, &st))
        return;
    DWORD result = 0;
    try
    {
        if (argc != 3 || !valid(argv[1], argv[2]))
            throw DWORD(ERROR_INVALID_PARAMETER);
        Handle mutex(CreateMutexW(nullptr, FALSE, L"Global\\RouteLock.Configuration"));
        win(mutex.h != nullptr);
        DWORD wait = WaitForSingleObject(mutex.h, 0);
        if (wait != WAIT_OBJECT_0 && wait != WAIT_ABANDONED)
            throw DWORD(ERROR_BUSY);
        try
        {
            execute(argv[1], argv[2]);
        }
        catch (...)
        {
            ReleaseMutex(mutex.h);
            throw;
        }
        ReleaseMutex(mutex.h);
    }
    catch (DWORD e)
    {
        result = e ? e : ERROR_GEN_FAILURE;
    }
    catch (...)
    {
        result = ERROR_GEN_FAILURE;
    }
    st.dwCurrentState = SERVICE_STOPPED;
    st.dwWin32ExitCode = result ? ERROR_SERVICE_SPECIFIC_ERROR : 0;
    st.dwServiceSpecificExitCode = result;
    SetServiceStatus(handle, &st);
}

wstring currentSid()
{
    Handle token;
    win(OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &token.h));
    DWORD size = 0;
    GetTokenInformation(token.h, TokenUser, nullptr, 0, &size);
    if (!size)
        throw GetLastError();
    vector<BYTE> buffer(size);
    win(GetTokenInformation(token.h, TokenUser, buffer.data(), size, &size));
    LPWSTR sid = nullptr;
    win(ConvertSidToStringSidW(((TOKEN_USER *)buffer.data())->User.Sid, &sid));
    LocalBuffer cleanup{sid};
    return sid;
}

wstring descriptor(const wstring &sid)
{
    // Deny network logons. Only SYSTEM and administrators have full access.
    // 0x14 grants the local owner SERVICE_START and SERVICE_QUERY_STATUS.
    return L"D:P(D;;0x14;;;NU)(A;;0xf01ff;;;SY)(A;;0xf01ff;;;BA)(A;;0x14;;;" + sid + L")";
}

void configure(bool remove)
{
    if (!IsUserAnAdmin())
        throw DWORD(ERROR_ACCESS_DENIED);
    auto path = root + L"\\Switch.exe", bin = L"\"" + path + L"\" service";
    wchar_t exe[32768]{};
    win(GetModuleFileNameW(nullptr, exe, 32768) != 0);
    if (_wcsicmp(path.c_str(), exe) != 0)
        throw DWORD(ERROR_BAD_PATHNAME);
    standardPath(root);
    standardPath(path);
    ScHandle scm(
        OpenSCManagerW(nullptr, nullptr, SC_MANAGER_CONNECT | (remove ? 0 : SC_MANAGER_CREATE_SERVICE)));
    const DWORD rights = SERVICE_QUERY_CONFIG | SERVICE_QUERY_STATUS | WRITE_DAC | DELETE;
    SC_HANDLE obj = OpenServiceW(scm.h, switchName, rights);
    bool created = false;
    if (!obj)
    {
        if (GetLastError() != ERROR_SERVICE_DOES_NOT_EXIST)
            throw GetLastError();
        if (remove)
            return;
        obj = CreateServiceW(scm.h, switchName, L"RouteLock Switch", rights, SERVICE_WIN32_OWN_PROCESS,
                             SERVICE_DEMAND_START, SERVICE_ERROR_NORMAL, bin.c_str(), nullptr, nullptr,
                             L"BFE\0\0", nullptr, nullptr);
        created = true;
    }
    ScHandle target(obj);
    try
    {
        vector<BYTE> data(8192);
        DWORD size = 0;
        auto cfg = (QUERY_SERVICE_CONFIGW *)data.data();
        win(QueryServiceConfigW(obj, cfg, (DWORD)data.size(), &size));
        if (cfg->dwServiceType != SERVICE_WIN32_OWN_PROCESS || cfg->dwStartType != SERVICE_DEMAND_START ||
            _wcsicmp(bin.c_str(), cfg->lpBinaryPathName) != 0 ||
            _wcsicmp(L"LocalSystem", cfg->lpServiceStartName) != 0)
            throw DWORD(ERROR_INVALID_DATA);
        SERVICE_STATUS st{};
        win(QueryServiceStatus(target.h, &st));
        if (st.dwCurrentState != SERVICE_STOPPED)
            throw DWORD(ERROR_BUSY);
        if (remove)
        {
            win(DeleteService(target.h));
            return;
        }
        LocalBuffer d;
        win(ConvertStringSecurityDescriptorToSecurityDescriptorW(descriptor(currentSid()).c_str(),
                                                                 SDDL_REVISION_1, &d.p, nullptr));
        win(SetServiceObjectSecurity(target.h, DACL_SECURITY_INFORMATION, d.p));
    }
    catch (...)
    {
        if (created)
            DeleteService(obj);
        throw;
    }
}

DWORD sendCommand(const wstring &verb, const wstring &rev)
{
    if (verb != L"check" && !valid(verb, rev))
        return ERROR_INVALID_PARAMETER;
    ScHandle scm(OpenSCManagerW(nullptr, nullptr, SC_MANAGER_CONNECT));
    ScHandle controller(OpenServiceW(scm.h, switchName, controlAccess));
    if (verb == L"check")
        return 0;
    const wchar_t *args[] = {verb.c_str(), rev.c_str()};
    win(StartServiceW(controller.h, 2, args));
    for (int i = 0; i < (verb == L"rules" ? 800 : 350); i++)
    {
        SERVICE_STATUS st{};
        win(QueryServiceStatus(controller.h, &st));
        if (st.dwCurrentState == SERVICE_STOPPED)
            return st.dwWin32ExitCode == ERROR_SERVICE_SPECIFIC_ERROR ? st.dwServiceSpecificExitCode
                                                                      : st.dwWin32ExitCode;
        Sleep(100);
    }
    return ERROR_TIMEOUT;
}

int selfTest()
{
    const wchar_t *id = L"0123456789ABCDEF";
    if (!valid(L"rules", wstring(64, L'A')) || valid(L"rules", id) ||
        valid(L"rules", wstring(63, L'A') + L"/"))
        return 7;
    if (!valid(L"on", id) || !valid(L"off", L"-") || !valid(L"pause", id) || !valid(L"resume", id) ||
        !valid(L"verify", id))
        return 1;
    for (auto verb : {L"install", L"apply", L"rescue", L"keep", L"service", L"off", L"on ", L""})
        if (valid(verb, id))
            return 2;
    for (auto rev : {L"-", L"", L"0123456789ABCDEX", L"0123456789ABCDEF0", L"..\\path"})
        if (valid(L"on", rev))
            return 3;
    LocalBuffer d;
    win(ConvertStringSecurityDescriptorToSecurityDescriptorW(descriptor(currentSid()).c_str(),
                                                             SDDL_REVISION_1, &d.p, nullptr));
    BOOL present = FALSE, defaulted = FALSE;
    PACL acl = nullptr;
    void *raw = nullptr;
    win(GetSecurityDescriptorDacl(d.p, &present, &acl, &defaulted));
    if (!present || !acl || acl->AceCount != 4)
        return 4;
    win(GetAce(acl, 3, &raw));
    auto ace = (ACCESS_ALLOWED_ACE *)raw;
    if (ace->Header.AceType != ACCESS_ALLOWED_ACE_TYPE || ace->Mask != controlAccess)
        return 5;
    win(GetAce(acl, 0, &raw));
    if (((ACE_HEADER *)raw)->AceType != ACCESS_DENIED_ACE_TYPE)
        return 6;
    return 0;
}
} // namespace
int WINAPI wWinMain(HINSTANCE, HINSTANCE, LPWSTR, int)
{
    try
    {
        int n = 0;
        auto args = CommandLineToArgvW(GetCommandLineW(), &n);
        if (!args)
            return ERROR_INVALID_PARAMETER;
        LocalBuffer cleanup{args};
        PWSTR dir = nullptr;
        if (FAILED(SHGetKnownFolderPath(FOLDERID_ProgramFiles, 0, nullptr, &dir)))
            return 2;
        root = wstring(dir) + L"\\RouteLock";
        CoTaskMemFree(dir);
        core = root + L"\\Private\\sing-box.exe";
        if (n < 2 || n > 3)
            return ERROR_INVALID_PARAMETER;
        wstring verb = args[1];
        if (n == 3)
        {
            if (verb == L"admin-on" && IsUserAnAdmin())
            {
                execute(L"on", args[2]);
                return 0;
            }
            return (int)sendCommand(verb, args[2]);
        }
        if (verb == L"service")
        {
            SERVICE_TABLE_ENTRYW table[] = {{(LPWSTR)switchName, switchMain}, {nullptr, nullptr}};
            win(StartServiceCtrlDispatcherW(table));
            return 0;
        }
        if (verb == L"setup" || verb == L"revoke")
        {
            configure(verb == L"revoke");
            return 0;
        }
        if (verb == L"check")
            return (int)sendCommand(verb, L"");
        if (verb == L"self-test")
            return selfTest();
        return ERROR_INVALID_PARAMETER;
    }
    catch (DWORD err)
    {
        return (int)(err ? err : ERROR_GEN_FAILURE);
    }
    catch (...)
    {
        return ERROR_GEN_FAILURE;
    }
}
