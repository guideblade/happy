#pragma once
#include <sddl.h>
#include <unordered_map>
#include <charconv>
#include <array>

// New routers send one typed record per final tunnel decision. Only legacy
// streams need connection IDs to correlate separate diagnostic lines.
struct TrafficLog
{
    bool structured = false;
    ULONGLONG lastSequence = 0, lastMissed = 0;
    struct Flow
    {
        ULONGLONG tick;
        string source, destination, network, path, domain, pendingOwner, owner;
    };
    unordered_map<unsigned, Flow> flows;

    // Match Rule.ValidAccount: a local/domain or cloud account followed by
    // four canonical unsigned DWORDs. Never forward arbitrary diagnostic text.
    static bool account(string_view sid)
    {
        if (!sid.starts_with("S-1-5-21-") && !sid.starts_with("S-1-12-1-"))
            return false;
        sid.remove_prefix(9);
        for (int part = 0; part < 4; ++part)
        {
            unsigned value = 0;
            auto end = sid.data() + sid.size();
            auto number = from_chars(sid.data(), end, value);
            if (number.ec != errc{} || (sid.front() == '0' && number.ptr != sid.data() + 1))
                return false;
            if (part == 3)
                return number.ptr == end;
            if (number.ptr == end || *number.ptr != '-')
                return false;
            sid.remove_prefix(number.ptr - sid.data() + 1);
        }
        return false;
    }

    void expire(ULONGLONG now)
    {
        erase_if(flows, [now](const auto &entry) { return now - entry.second.tick > 15000; });
    }

    static bool namedRoute(string_view route)
    {
        return route == "Direct" ||
               (route.size() == 32 && route.find_first_not_of("0123456789abcdef") == string_view::npos);
    }

    string decision(string_view line, ULONGLONG now)
    {
        if (line.size() >= 4096 || !line.starts_with("HAPPY2\t"))
            return {};
        line.remove_prefix(7);
        auto data = line;
        array<string_view, 12> fields;
        for (auto &field : fields)
        {
            auto end = line.find('\t');
            if ((end == string_view::npos) != (&field == &fields.back()))
                return {};
            field = line.substr(0, end);
            if (any_of(field.begin(), field.end(), [](unsigned char c) { return c < 32 || c == 127; }))
                return {};
            if (end != string_view::npos)
                line.remove_prefix(end + 1);
        }
        auto number = [](string_view word, auto &value) {
            auto end = word.data() + word.size();
            auto result = from_chars(word.data(), end, value);
            return result.ec == errc{} && result.ptr == end;
        };
        auto endpoint = [](string_view value) {
            return value.size() <= 80 && value.find(':') != string_view::npos &&
                   value.find_first_not_of("0123456789ABCDEFabcdef:.[]%") == string_view::npos;
        };
        ULONGLONG tick, sequence, missed;
        unsigned index;
        if (!number(fields[0], tick) || tick > now || now - tick > 30000 ||
            (fields[1] != "tcp" && fields[1] != "udp") || !endpoint(fields[2]) || !endpoint(fields[3]) ||
            fields[4].size() > 254 || fields[4].find_first_of("/\\:@?#") != string_view::npos ||
            fields[5].find("://") != string_view::npos || (!namedRoute(fields[6]) && fields[6] != "Block") ||
            (fields[7] != "0" && fields[7] != "1") ||
            (!fields[8].empty() && (fields[5].empty() || !account(fields[8]))) || !number(fields[9], index) ||
            !number(fields[10], sequence) || sequence <= lastSequence || !number(fields[11], missed) ||
            missed < lastMissed)
            return {};
        lastSequence = sequence;
        lastMissed = missed;
        return string(data) + '\n';
    }

    string observe(string_view line, ULONGLONG now)
    {
        if (structured)
            return decision(line, now);
        if (!line.starts_with("INFO[") && !line.starts_with("DEBUG["))
            return {};
        auto start = line.find("] [");
        if (start == string_view::npos)
            return {};
        line.remove_prefix(start + 3);
        unsigned id = 0;
        auto num = from_chars(line.data(), line.data() + line.size(), id);
        auto end = line.find("] ");
        if (num.ec != errc{} || num.ptr == line.data() + line.size() || *num.ptr != ' ' ||
            end == string_view::npos || end > 40)
            return {};
        line.remove_prefix(end + 2);
        if (any_of(line.begin(), line.end(), [](unsigned char c) { return c < 32; }))
            return {};
        auto take = [&](string_view prefix) {
            if (!line.starts_with(prefix))
                return false;
            line.remove_prefix(prefix.size());
            return true;
        };

        if (take("inbound/tun[tun-in]: inbound "))
        {
            bool udp = take("packet ");
            if (take("connection from "))
            {
                if (flows.size() >= 1024)
                    flows.clear();
                flows[id] = Flow{now, string(line), {}, udp ? "udp" : "tcp", {}, {}, {}, {}};
            }
            else if (take("connection to ") && flows.contains(id))
                flows[id].destination = line;
            return {};
        }
        auto it = flows.find(id);
        if (it == flows.end() || !take("router: "))
            return {};
        Flow &flow = it->second;
        // Pair only adjacent router diagnostics for this connection. A path
        // may itself contain text resembling a process-owner diagnostic.
        if (take("found process path: "))
        {
            flow.path = line;
            flow.owner.clear();
            if (!line.empty())
                flow.owner.swap(flow.pendingOwner);
            flow.pendingOwner.clear();
            return {};
        }
        flow.pendingOwner.clear();
        if (take("found process owner: "))
        {
            if (account(line))
                flow.pendingOwner = line;
        }
        else if (take("found fakeip domain: "))
            flow.domain = line;
        else if (take("match["))
        {
            auto separator = line.rfind(" => ");
            auto bracket = line.find(']');
            if (separator == string_view::npos || bracket >= separator)
                return {};
            // A user-only condition is that account's default. A user plus
            // any app or destination is an ordinary explicit rule.
            auto condition = line.substr(bracket + 1, separator - bracket - 1);
            constexpr string_view user = " user=";
            bool fallback =
                condition.empty() || (condition.starts_with(user) && account(condition.substr(user.size())));
            line.remove_prefix(separator + 4);
            if (line.starts_with("resolve"))
                return {}; // WireGuard resolution precedes its routing action.
            string route;
            if (line == "reject")
                route = "Block";
            else if (take("route(") && line.ends_with(')'))
            {
                line.remove_suffix(1);
                if (namedRoute(line))
                    route = line;
            }
            string result;
            if (!route.empty() && !flow.destination.empty() && now - flow.tick <= 15000)
            {
                result = to_string(flow.tick) + "\t" + flow.network + "\t" + flow.source + "\t" +
                         flow.destination + "\t" + flow.domain + "\t" + flow.path + "\t" + route +
                         (fallback ? "\t1" : "\t0");
                if (!flow.owner.empty())
                    result += "\t" + flow.owner;
                result += '\n';
            }
            flows.erase(it);
            return result;
        }
        return {};
    }
};

// Local, read-only and non-blocking. A missing viewer, a full buffer or a
// failed setup must never affect routing or the lifetime of the service.
struct TrafficPipe
{
    Handle server;
    TrafficLog log;
    string header;
    bool connected = false;
    ULONGLONG last = 0;

    void open(const string &revision, bool paused, const string &generation = {})
    {
        Handle file(CreateFileW((root + L"\\Private\\logs.sid").c_str(), GENERIC_READ, FILE_SHARE_READ,
                                nullptr, OPEN_EXISTING, FILE_FLAG_OPEN_REPARSE_POINT, nullptr));
        char buf[200];
        DWORD n = 0;
        if (file.h == INVALID_HANDLE_VALUE || !ReadFile(file.h, buf, sizeof(buf), &n, nullptr) || n == 0 ||
            n >= sizeof(buf))
            return;
        string_view sid(buf, n);
        if (!sid.starts_with("S-1-") || sid.substr(4).find_first_not_of("0123456789-") != string_view::npos)
            return;
        wstring acl = L"O:SYG:SYD:P(A;;GA;;;SY)(A;;GR;;;" + wstring(sid.begin(), sid.end()) + L")";
        PSECURITY_DESCRIPTOR sd = nullptr;
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(acl.c_str(), SDDL_REVISION_1, &sd, nullptr))
            return;
        SECURITY_ATTRIBUTES sa{sizeof(sa), sd, FALSE};
        server.reset(CreateNamedPipeW(
            L"\\\\.\\pipe\\RouteLock.Traffic.1", PIPE_ACCESS_OUTBOUND | FILE_FLAG_FIRST_PIPE_INSTANCE,
            PIPE_TYPE_MESSAGE | PIPE_NOWAIT | PIPE_REJECT_REMOTE_CLIENTS, 1, 262144, 0, 0, &sa));
        LocalFree(sd);
        log.structured = !generation.empty();
        header = revision + (paused ? "\t1" : "\t0");
        if (log.structured)
            header += "\t" + generation;
        header += '\n';
    }

    void send(string_view data)
    {
        DWORD written = 0;
        if (!WriteFile(server.h, data.data(), (DWORD)data.size(), &written, nullptr) ||
            written != data.size())
        {
            connected = false;
            DisconnectNamedPipe(server.h);
            log.flows.clear();
        }
    }
    void poll()
    {
        if (!server.h || server.h == INVALID_HANDLE_VALUE)
            return;
        ULONGLONG now = GetTickCount64();
        if (!connected)
        {
            if (!ConnectNamedPipe(server.h, nullptr))
            {
                DWORD err = GetLastError();
                if (err == ERROR_NO_DATA)
                    DisconnectNamedPipe(server.h);
                if (err != ERROR_PIPE_CONNECTED)
                    return;
            }
            connected = true;
            last = now;
            send(header);
        }
        else if (now - last >= 1000)
        {
            log.expire(now);
            send("\n");
            last = now;
        }
    }
    void observe(string_view line)
    {
        if (connected)
        {
            auto event = log.observe(line, GetTickCount64());
            if (!event.empty())
                send(event);
        }
    }
};
