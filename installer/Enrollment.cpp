// Setup loads this DLL from its own embedded payload. Never ask an unelevated
// helper to supply an account name, SID, service path or permission descriptor.
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <aclapi.h>
#include <sddl.h>
#include <strsafe.h>
#include <wtsapi32.h>

#pragma comment(lib, "advapi32")
#pragma comment(lib, "wtsapi32")

namespace
{
struct Local
{
    void *p{};
    ~Local()
    {
        LocalFree(p);
    }
};

bool trusted(PSID sid)
{
    if (IsWellKnownSid(sid, WinLocalSystemSid) || IsWellKnownSid(sid, WinBuiltinAdministratorsSid))
        return true;
    Local installer;
    return ConvertStringSidToSidW(L"S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464",
                                  &installer.p) &&
           EqualSid(sid, installer.p);
}

bool protectedEntry(HANDLE file)
{
    BY_HANDLE_FILE_INFORMATION attrs{};
    if (!GetFileInformationByHandle(file, &attrs) || attrs.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT ||
        (!(attrs.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) && attrs.nNumberOfLinks != 1))
        return false;
    Local descriptor;
    PSID owner{};
    PACL acl{};
    if (GetSecurityInfo(file, SE_FILE_OBJECT, OWNER_SECURITY_INFORMATION | DACL_SECURITY_INFORMATION, &owner,
                        nullptr, &acl, nullptr, &descriptor.p) != ERROR_SUCCESS ||
        !owner || !trusted(owner) || !acl || !IsValidAcl(acl))
        return false;

    constexpr DWORD write = FILE_WRITE_DATA | FILE_APPEND_DATA | FILE_WRITE_EA | FILE_WRITE_ATTRIBUTES |
                            FILE_DELETE_CHILD | DELETE | WRITE_OWNER | WRITE_DAC | GENERIC_ALL | GENERIC_WRITE;
    for (DWORD i = 0; i < acl->AceCount; ++i)
    {
        void *raw{};
        if (!GetAce(acl, i, &raw))
            return false;
        auto ace = static_cast<ACCESS_ALLOWED_ACE *>(raw);
        if (ace->Header.AceType == ACCESS_DENIED_ACE_TYPE)
            continue;
        if (ace->Header.AceType != ACCESS_ALLOWED_ACE_TYPE)
            return false;
        if (ace->Mask & write && !trusted(&ace->SidStart) &&
            !((ace->Header.AceFlags & INHERIT_ONLY_ACE) && IsWellKnownSid(&ace->SidStart, WinCreatorOwnerSid)))
            return false;
    }
    return true;
}

bool describe(PSID user, wchar_t *sid, DWORD sidSize, wchar_t *display, DWORD displaySize)
{
    Local text;
    if (!ConvertSidToStringSidW(user, reinterpret_cast<LPWSTR *>(&text.p)) ||
        FAILED(StringCchCopyW(sid, sidSize, static_cast<LPWSTR>(text.p))))
        return false;
    if (!display)
        return true;

    wchar_t name[256], domain[256];
    DWORD names = ARRAYSIZE(name), domains = ARRAYSIZE(domain);
    SID_NAME_USE use{};
    return LookupAccountSidW(nullptr, user, name, &names, domain, &domains, &use) && use == SidTypeUser &&
           SUCCEEDED(StringCchPrintfW(display, displaySize, L"%s\\%s (%s)", domain, name, sid));
}

bool currentAccount(wchar_t *sid, DWORD sidSize, wchar_t *display, DWORD displaySize)
{
    alignas(TOKEN_USER) BYTE buffer[sizeof(TOKEN_USER) + SECURITY_MAX_SID_SIZE];
    DWORD required{};
    return GetTokenInformation(GetCurrentProcessToken(), TokenUser, buffer, sizeof(buffer), &required) &&
           describe(reinterpret_cast<TOKEN_USER *>(buffer)->User.Sid, sid, sidSize, display, displaySize);
}

struct SessionField
{
    LPWSTR text{};
    bool query(WTS_INFO_CLASS field)
    {
        DWORD bytes{};
        return WTSQuerySessionInformationW(WTS_CURRENT_SERVER_HANDLE, WTS_CURRENT_SESSION, field, &text,
                                           &bytes) &&
               bytes >= 2 * sizeof(wchar_t) && text && *text;
    }
    ~SessionField()
    {
        if (text)
            WTSFreeMemory(text);
    }
};
} // namespace

extern "C" __declspec(dllexport) BOOL WINAPI ProtectedEntry(const wchar_t *path)
{
    HANDLE file = CreateFileW(path, READ_CONTROL | FILE_READ_ATTRIBUTES,
                              FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr, OPEN_EXISTING,
                              FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, nullptr);
    if (file == INVALID_HANDLE_VALUE)
        return FALSE;
    bool ok = protectedEntry(file);
    CloseHandle(file);
    return ok;
}

extern "C" __declspec(dllexport) BOOL WINAPI MachineInstaller()
{
    DWORD session{};
    wchar_t sid[128];
    return ProcessIdToSessionId(GetCurrentProcessId(), &session) && session == 0 &&
           currentAccount(sid, ARRAYSIZE(sid), nullptr, 0) && wcscmp(sid, L"S-1-5-18") == 0;
}

extern "C" __declspec(dllexport) BOOL WINAPI ExistingAccounts(const wchar_t *sid, wchar_t *controller,
                                                            wchar_t *administrator, DWORD displaySize)
{
    Local owner;
    wchar_t text[128];
    return ConvertStringSidToSidW(sid, &owner.p) &&
           describe(owner.p, text, ARRAYSIZE(text), controller, displaySize) &&
           currentAccount(text, ARRAYSIZE(text), administrator, displaySize);
}

extern "C" __declspec(dllexport) BOOL WINAPI SetupAccounts(wchar_t *sid, DWORD sidSize, wchar_t *controller,
                                                        wchar_t *administrator, DWORD displaySize)
{
    // Query the user signed into this Windows session even if a different
    // administrator answered UAC. Setup independently verifies that the
    // original, unelevated process has exactly the resolved token SID.
    DWORD session{};
    SessionField user, domain;
    wchar_t account[512], adminSid[128], resolved[256];
    alignas(SID) BYTE buffer[SECURITY_MAX_SID_SIZE];
    DWORD size = sizeof(buffer), domains = ARRAYSIZE(resolved);
    SID_NAME_USE use{};
    return ProcessIdToSessionId(GetCurrentProcessId(), &session) && session != 0 &&
           currentAccount(adminSid, ARRAYSIZE(adminSid), administrator, displaySize) &&
           user.query(WTSUserName) && domain.query(WTSDomainName) &&
           SUCCEEDED(StringCchPrintfW(account, ARRAYSIZE(account), L"%s\\%s", domain.text, user.text)) &&
           LookupAccountNameW(nullptr, account, buffer, &size, resolved, &domains, &use) &&
           use == SidTypeUser && describe(buffer, sid, sidSize, controller, displaySize);
}
