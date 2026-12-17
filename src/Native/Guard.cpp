#include "RouterRuntime.hpp"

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
        if (arg == L"check-counters")
        {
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
