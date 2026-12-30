# Happy for Windows
**Windows x64 · .NET 10 Desktop**

## Install, update or remove Happy

**All Windows users on this PC can read VPN keys and subscription links and edit the same routes and rules.** Only install Happy if you trust everyone who uses the PC.

When upgrading from separate account settings, exit Happy from the tray in each session. **Run Setup from the Windows account that saved the active configuration.** If protection is off, choose the account with the routes you want to keep. Setup asks you to confirm sharing and preserves the old per-account files without merging them. If an automatic update needs this confirmation, run the installer manually.

While protection is active, the saved routing settings must match the running configuration for the first import. If Setup stops, check the Windows account and review pending changes in the previous editor before retrying. Once migration is complete, signing in to another account or reinstalling Happy leaves the shared configuration in place. See [Local data and recovery](#local-data-and-recovery).

Check the SHA-256 against the release notes and run the Windows x64 installer. Windows asks for approval to install Happy in `%ProgramFiles%\Happy` and add Happy and Happy Emergency Unlock to Start for all users. Setup includes Microsoft's .NET 10 Desktop Runtime. On a new PC the Home screen opens empty and disconnected. Windows also asks for approval on updates.

When upgrading from 1.1, the shared app retires each account’s old desktop files and shortcuts when it runs normally under that account.

Choose **Home → Add route**. For a provider subscription, name the route, paste the HTTPS link, select **Load servers**, then choose a server and **Use server**. For a single server, use the clipboard or import a file. The first route becomes the default. [Test your first connection](#first-connection) before relying on it.

In **Settings → Updates**, select **Check now** or choose a schedule for this Windows account. By default Happy checks GitHub shortly after startup and daily while open, including in the tray. GitHub sees the IP used for that request. Choose **Manual only** to disable background checks. A dot beside Settings means a newer stable version is available.

Happy checks that the latest stable release points to a commit on `main`. **Check now** shows **Happy is up to date** until an update is ready to download. Available updates follow your chosen update mode. Installing an update changes the version for everyone on this PC.

Starting with 1.3.2, Happy checks the public release link first. If there's a new version, Happy verifies its signed release details and compares the tag and branch with GitHub. Most checks work even when GitHub's API limits requests. If a fallback check hits the limit, Settings shows the local retry time. Automatic modes retry then. You can always select **Check now** to try the public route again.

If a check fails, **Download from GitHub** lets you open or copy the official release link. To update manually, compare the SHA-256 of the Windows x64 installer with the release notes, save your edits and exit Happy from the tray in each Windows session. Your VPN can stay connected. Run the installer over the existing copy. If the checksum differs, stop.

The clock opens **Update history**. The circular arrows run **Check now**. When a check finds an update, **Download update** replaces the arrows for one hour. After that, check again to download the latest release. A verified download keeps **Install and restart** available. If a download is interrupted, Happy retries once with a fresh file. You can also choose **Download update** again. Happy verifies the completed file before offering to install it.

Use **Download update** above **Home** to jump to Settings and start the download. Once the installer is ready, that button reads **Update**. Selecting it starts installation and restarts the editor.

**Download automatically** prepares the installer and waits for you to choose **Install and restart**. **Download and install** also installs when the editor is idle in the tray or when you exit. The editor returns to the tray after a background update. If you chose Exit, it stays closed. A major upgrade such as 1.x to 2.x always requires you to select both download and install. Happy checks the release again and verifies the installer against the SHA-256 in the signed release details before launching it. If GitHub cannot confirm the release, even a downloaded installer waits for a successful check. The installer itself has no Windows publisher signature.

Only the desktop app restarts during an update. The running VPN service, active routes and lockdown stay in place. For a manual update, finish any open edits and choose **Exit Happy** in the tray in every Windows session. Starting with 1.3.0, you can also press **Ctrl+Shift+Q** in the editor and confirm. Closing the window normally leaves Happy in the tray. Setup waits for editors to exit and leaves a busy editor open. A replacement installer with the same version number requires a manual update.

After an upgrade, **What’s new?** opens the next time you see the editor. It shows one section for each missed version, newest first. Starting in the tray keeps the notes unread. Select **Don’t show again** to stop these popups. Update checks and downloads continue on your chosen schedule.

Open **Settings → Updates → Update history** to read the full history offline from version 1.0.1 onward. Use **Previous** and **Next** to browse three releases per page. Each page opens with its newest release expanded. Select a version to read its notes or select the open version to collapse it. Clear **Don’t show again** to bring back popups for future updates.

Before removing Happy, switch off the connection and select **Exit Happy** in the tray. Use **Settings → Apps → Installed apps** in Windows to remove the desktop app. Uninstall keeps encrypted settings and the machine service files. To revoke switch and rule permissions, use **Settings → Windows approval** before uninstalling. Other Windows users may still rely on the service.

### Local data and recovery

Happy stores the shared configuration in `%ProgramFiles%\Happy Routing`. Windows DPAPI encrypts the files for this PC. Every local user can decrypt and change them.

- `policy.bin` holds routes, rules, account overrides and subscription credentials.
- `policy.1.bin` through `policy.5.bin` hold the last five shared edits. The newest backup is `policy.1.bin`.
- `catalogs.bin` holds refreshed server lists. Refreshing a subscription leaves the selected server and the five policy backups intact. A missing catalog can be refreshed.
- `installation.bin` stores the device seed used by subscriptions that require registration.

To restore the most recent backup, run `& "$env:ProgramFiles\Happy\Happy.exe" --restore-policy 1` in PowerShell on the same PC. Choose a number from 1 to 5 for an older copy. Confirm the shared change. Happy validates the backup and saves the current version before restoring it. Review all accounts’ routes and rules before choosing **Apply changes**. The running connection stays unchanged until then.

Each account keeps its language, accent, update preferences, recordings, session totals and pending domain checks in `%LOCALAPPDATA%\RouteLock`. Windows encrypts `domain-checks.bin` for that account. Setup backs up local settings in `Backups\Updates` before replacing the editor. To recover preferences, exit Happy and restore the relevant files from a timestamped folder under the same account. Any old `policy.bin` and `installation.bin` in this profile remain encrypted for the original account. They cannot replace the machine-encrypted files in the shared folder.

## The editor

Keyboard navigation outlines the focused control. Moving or clicking the mouse, scrolling, and using touch or pen hide the outline. Selections and text cursors stay visible.

Hold **Ctrl** to reveal the sidebar shortcuts. Press **1** for Home, **2** for Routing rules, **3** for Ad blocking or **4** for Connection. From the bottom up, press **0** for Settings, **9** for Logs or **8** for Tools. You can use the number row or the numeric keypad. **Ctrl** + **`** opens the Global default route editor. The update button above Home leaves these assignments unchanged.

With a mouse, trackpad or hovering pen, the item under the pointer highlights immediately, even while scrolling. Each highlight fades over 110 ms when you leave its item, even when you move directly to the next one. Touch taps work without hover. Turn off animation effects in Windows accessibility settings to remove motion from the interface.

Choose **Settings → Language → Русский** to use Happy in Russian. To switch back, choose **Настройки → Язык интерфейса → English**. The language changes immediately and is saved for your Windows account. It leaves saved routes, rules and the active connection untouched.

In **Settings → Accent color**, pick a preset, drag the color and hue controls, or enter six hex digits. Use the arrow keys for fine adjustments and hold Shift for larger steps. Happy saves the color for your Windows account as you go. The default is gold (`#FFBC26`). Updates preserve your saved color. **Reset to default** restores gold.

**Settings → About Happy** shows the installed version, build ID when available and Windows architecture. Use **Copy version** to share those details in a bug report. **Licenses** opens the local notices for the bundled engines, driver, fonts and flag artwork.

Happy was previously called RouteLock. Windows services, the network adapter, recovery prompts and storage folders retain the RouteLock name so existing installations keep their settings and emergency access.

## Recover normal internet access

Normally, use **Off** in the banner. If the switch fails, go to **Connection → Recovery → Emergency unlock**. If the editor is unavailable, open **Start → Happy Emergency Unlock**. Choose **Yes** and approve Windows elevation. This standalone tool works without the desktop app or an internet connection. It stops Happy, returns its service to manual startup and removes only Happy's own filters. This restores ordinary Windows routing, so apps can then connect outside the VPN. Other VPNs or firewall policies can still affect your connection.

If the shortcut is missing, open **Guard.exe** in the app folder under LocalAppData → Programs → RouteLock or in Program Files → RouteLock. With the app installed, a local administrator can also run the command below in an elevated PowerShell window.

~~~powershell
$tool = Join-Path $env:ProgramFiles 'RouteLock\Guard.exe'
$run = Start-Process -FilePath $tool -ArgumentList 'rescue' -Wait -PassThru -WindowStyle Hidden
$run.ExitCode
~~~

Zero means the operation succeeded. Keep the recovery tool and an administrator account available. Never delete the program files while lockdown is active.

## Connect or disconnect

The switch in the top right controls the entire PC. Turning it on enables lockdown across restarts. The banner shows **Connected** when the router reports ready, or **Routing on** when the active settings include a Direct default. A waiting or stopped tunnel can leave traffic blocked. Switching off restores ordinary Windows networking, including for apps assigned to a VPN.

**Apply changes** appears when the active router has settings waiting to be applied. A subscription refresh alone leaves the active settings unchanged. Happy waits for the updated router to become ready. If that fails it attempts to restore the previous active settings. Check the banner before retrying.

**Connection → Pause VPNs** keeps lockdown enabled. Direct rules and Direct defaults continue to work. VPN routes stay blocked until you choose **Resume VPNs**. With no VPN profiles there is nothing to pause. If the router itself is down, even Direct rules can be unavailable. Use the independent Emergency Unlock shortcut if needed.

### Use Zapret for Direct connections

On **Connection**, turn on **Use Zapret for Direct connections** and approve the Windows administrator prompt. The switch is off by default and applies to all Windows accounts. Happy downloads and verifies its own copy of Zapret and uses the WinDivert driver while routing is on. If Happy is already connected with an older router, choose **Logs → Update router**. This keeps your active routing rules in place. Reopen the site or app to make a new connection.

Zapret can help with access to supported sites and services, including YouTube and Discord. It can try another setting for a host after detecting repeated failures. Results depend on the network. **Direct connections still expose your public IP address.** VPN and Block rules keep their usual behavior. Zapret can stay active while VPNs are paused. If the helper cannot run or all reserved ports are busy, Direct connections continue normally.

Happy checks for a matching, verified Zapret package when it installs or upgrades the router. If a download fails, use **Update Zapret** or **Try again** on Connection. Turn off the switch to stop using Zapret. Choose **Remove Zapret** to delete Happy’s copy. Other installations and shared driver services are left alone.

### Reach a local server from another device

To reach a local device such as an SSH server or NAS when your default route is a VPN, add an **IP / CIDR** rule for its address, select **Direct** and apply the change. For example, `192.168.1.50/32` selects one device. Happy applies your normal routing rules to private IPv4 and unique local IPv6 subnets on physical Ethernet and Wi-Fi adapters. If you upgraded while connected, choose **Logs → Update router** first.

While the Happy router is running, devices on the same IPv4 or IPv6 subnet can connect to TCP servers on this PC over a physical Ethernet or Wi-Fi adapter with the Windows **Private** network profile. Windows Firewall still decides which apps and ports accept connections. This inbound exception covers TCP only.

If you updated Happy while connected, choose **Update router** in the banner. With pending edits, use **Logs → Update router** to keep those edits pending. Connections may pause briefly.

For example, run `pnpm dev --host` in a Vite project. On your phone, open the URL with the PC’s Wi-Fi or Ethernet address and the port Vite printed. Skip the RouteLock adapter address (`172.29.227.1`).

### Open Happy at sign-in

Under **Settings → Startup**, select **Start Happy in the tray when I sign in**. Click the tray icon or launch Happy from Start to open the window. Clear the checkbox to disable automatic startup. If Windows has disabled Happy under **Settings → Apps → Startup**, enable it there too.

The routing service runs independently. **On** starts protection at boot, **Pause** keeps only Direct traffic available, and **Off** stays off. Opening or closing the window leaves that choice unchanged.

### Tray and session time

Closing the window keeps Happy in the Windows notification area. Click the Happy icon or open the app again to restore the window. Right-click for the current session, total usage and **Exit Happy**. Exiting asks for confirmation and leaves protection unchanged.

The banner and tray show elapsed protection time in hours and minutes. Pausing VPNs, applying settings and keeping a trial continue the session. Turning protection off ends it. The clock shows **9999** from 9,999 hours onward. **Settings** and the tray include the uncapped total across sessions. Happy keeps one local checkpoint in `%LOCALAPPDATA%\RouteLock\usage.json`, with no addresses, route names or traffic history.

When you reopen Happy, it uses the running service’s start time or the latest stop time to recover elapsed time. Sessions that both start and finish while the app is fully exited may be missing. Keeping Happy in the tray lets it observe each transition.

### Windows approval

Use **Settings → Approve this account** to authorize the current Windows administrator account once. The on-demand RouteLock Switch service can turn protection on or off, pause and resume with the last approved settings. The service exits after each request. Only one account can be assigned at a time.

**Settings → Approve rule changes** extends that permission to app, domain, exact host and IP or CIDR rules. Windows asks once during setup, which leaves current routing in place. The saved configuration must match the installed one during setup. With permission enabled, choose **Apply changes** in the top banner after editing rules. New rules can direct traffic through existing routes, Direct or Block. You can also change defaults to approved VPN routes or Block. Applying changed settings that include any Direct default still requires Windows approval. When protection is off, rule edits take effect the next time you turn it on.

The rule worker receives only routing data and revision identifiers over a temporary local pipe. It checks each match, limits destinations to approved routes, Direct and Block, and validates both the active and paused versions before replacing the encrypted settings. The worker accepts up to 10,000 rules and 10,000 account defaults in a request up to 2 MiB. Larger valid changes require separate Windows approval. Applying changes briefly interrupts existing connections. If the router cannot report the new revision, the worker attempts to restore the previous settings. The status check does not verify connectivity to every destination.

Other local programs running as the same user can also turn off lockdown and, if authorized, redirect traffic outside a VPN. Choose **Settings → Remove rule access** to keep just the power switch permission. **Remove account access** revokes both. Neither action interrupts the current connection.

Refreshing a subscription or choosing **Use server** saves settings locally. Approval for the old server does not extend to a new one. If you change servers while Happy is off, Windows asks for administrator approval the next time you turn Happy on. If Happy is already connected, this happens when you choose **Apply changes**. Happy explains why before opening the Windows prompt. Choose **Cancel** to keep the edit saved without activating it.

Adding a route, changing cache preferences, provisioning machine components, clearing the cache, running a trial and using Emergency Unlock also require Windows approval. Approve with the same Windows account that runs Happy.

## Routes and servers

A **route** is the named VPN that a rule can use. A **subscription** supplies a list of servers for one or more routes. Selecting or testing a server leaves the power switch unchanged.

1. Open **Home → Add route**. The first route becomes your default. You can change it with **Set default** or the route selector in the sidebar.
2. **Subscription link** imports your provider’s HTTPS server list. Select the server count to open the searchable list. Pick a server and choose **Use server**. This changes every rule that points to that route. **Refresh** fetches new data and keeps the selected server.
3. For two servers from one provider at the same time, pick the second one and check **Use as a separate route**. Give the route a unique name. Each route has its own selection and refresh action.
4. **Single server** accepts VLESS TCP with REALITY or TLS, WebSocket with TLS, a compatible JSON server, or a standard single-peer WireGuard configuration. A corporate VPN requiring a vendor client, device enrollment or interactive SSO is outside this version's supported formats. Use only routes your organization authorizes.
5. Click **Ping** to measure the selected server. For VLESS, Happy opens a fresh VPN connection and times an HTTPS GET to `https://www.gstatic.com/generate_204` through it. The test includes tunnel setup and waiting for response headers. It excludes starting the local engine and waiting for a test slot. The site sees the VPN exit address. Happy sends no cookies and follows no redirects. Only the expected HTTP 204 response earns a time. **VPN error** means the tunnel could not be opened. **HTTPS error** means the site check failed. Click the result to retry. WireGuard uses ICMP echo over the current route, which some networks block.
6. In **Servers**, choose **Ping all** to compare the whole list, even when search filters the rows. Happy checks up to six configurations concurrently. Servers that share an address can use different routes and get their own measurements. **Stop** keeps completed results. **Fastest first** puts successful responses first. Only **Use server** saves a selection.
7. While connected, Happy uses the router’s approved endpoints for VLESS tests. After a refresh, **Select first** identifies a new destination outside the router’s approved list. Select the server and apply the change to test it while connected. The router accepts up to 2,048 distinct subscription endpoints across approved routes. Disconnect to test a new list before saving it or to measure additional endpoints. If VPNs are paused, resume them to test. **Other VPN** means Windows reported another active tunnel with a gateway while Happy was disconnected. Disconnect the other VPN and retry.

### Default route

In **Routing rules**, Global and each Windows account start with a permanent **Default** rule. Select the pencil to edit it. It has no switch or delete action. **Unknown** shares the Global default. The highlighted route on **Home**, **Set default** and the selector at the bottom of the sidebar all refer to the same Global rule. Your existing default stays in place after upgrading.

All accounts see the same saved settings. A Global rule created from any account applies across the PC. Choose an account as the **Rule scope** for an exception that applies only to its traffic. Changes from another editor appear when your editor is idle. If someone saves while you’re editing, copy your unsaved input, close the dialog and review the latest settings before trying again. **Apply changes** activates all pending edits, including changes from other accounts.

Accounts start with **Use Global**. Choose a VPN, **Direct** or **Block unmatched traffic** for an account to override it. Choosing the same VPN as Global explicitly keeps that VPN even when Global changes. Select **Use Global** again and **Save default** to follow future changes. Use **Apply changes** to update a live session.

On a new PC Happy starts off with **Block** saved. While off, Windows handles traffic normally and Happy applies no rules. To run Happy without a VPN, choose **Direct** for Global or one account, save and turn Happy on. Direct uses your regular internet connection. Sites can see your public IP address. Global Direct also covers unmatched traffic when Windows cannot identify its owner. To restrict Direct to one account, keep Global on Block and set that account’s default to Direct.

Explicit rules take priority over defaults. If the chosen VPN fails, its traffic stays blocked. **Block unmatched traffic** keeps unmatched connections using that default offline while protection is active. To start from Off or run a trial, choose a VPN or Direct for at least one default. Adding a first VPN preserves an explicit Direct default.

## Logs

Open **Logs** while connected, then make a new connection in the app you want to check. Existing connections may stay open for a long time. Try restarting the app if nothing appears.

If you updated Happy while connected and **Logs** offers **Update router**, choose it and approve the Windows prompt with the same account. Leave Happy switched on. The router restarts with lockdown in place, so internet access may pause briefly and apps may need to reconnect. The update keeps the active rules and VPN pause state. Pending edits remain pending. During a temporary test, choose **Stay connected** first if you intend to keep protection enabled.

Happy tries to restore the previous router if startup or log verification fails. After an interrupted update, use the power switch and approve **Recover router** if offered. Review the recovered state before retrying. Emergency Unlock removes lockdown and recovery leaves it off.

- **App route** always comes first. **Default (Paris)** means the app inherits Paris. **Paris** alone means the app has its own rule. Select the badge to edit the rule under **Routing rules** or start a new one with the app path filled in. Saving leaves the global default alone. After returning to Logs, use **Apply changes** when ready.
- A second line shows when a connection took a different route. For one matching exception, Happy shows the domain, host or IP rule. With multiple exceptions, each route shows how many distinct rules matched. Expand the process to see which destinations matched them. **Recorded** shows a different route when the cause is uncertain, for example after a settings change.
- On processes and connections, **Route** shows the decision when the connection opened. **Direct** bypasses the VPN. **Block** means the router rejected the connection. A decision alone cannot confirm delivery or the public IP seen by a site.
- Hover over a recorded connection to compare the observed decision with the current saved rule. Older recordings may lack a revision. Missing observations count as gaps in the recording.
- Expand an app, then a **Process** row. Each group heading shows the recorded route once for all connections below it, newest first. Direct and Block come first, followed by specific VPNs and the default. Select a group heading to collapse it. Its count keeps updating.
- Open **Process details** to see the executable path, process ID and any recorded parent. This section starts collapsed. If paths differ across connections, Happy shows the differences beside the affected connections when you open the section.
- Expand **Global** for shared installations. **Unknown** inside Global holds portable apps and paths Happy cannot classify. Each account has a separate section for apps installed in its Windows profile. Folding a section leaves the timeline unchanged.
- A shared app appears once. Its **App route** is the Global rule or default. An account override appears on a separate clickable line when that account has connections on the displayed pages. **Default (Studio)** on that line means the account has its own fallback VPN. Selecting the badge starts an app rule for that account. Process details show the Windows account when available. Destination rules still take priority. Select a rule badge to edit it or open the list that supplied it.
- **Current rule** means the rule matches the destination now, but Happy cannot confirm it determined the recorded route. This can happen after a settings change, even if both routes say **Direct**.
- Repeated connections to the same destination and port share one row when the process, protocol, route and rule details match. The row shows the count and the first and last times in the current selection. Hover over the count for up to 12 exact timestamps. The timeline and saved files keep each event separately.
- Each process starts with its 12 most recent matching rows. **Show older connections** adds up to 24 more. The process and app badges summarize the displayed pages. Collapse a process to reset its page. Search includes older connections in the current selection.
- The rows describe connections at the time Happy recorded them. **No PID recorded** appears last under an app when the router supplied its path but Happy could not verify the Windows process ID. **Unidentified connections** at the bottom of the table have neither an app path nor a verified process ID. Expand that group to see its destinations directly. Neither label tells you whether a process has exited.
- A helper can have a different route from its parent. Happy looks up the Windows socket owner separately. The owner can be uncertain if a process exits or several apps share a port. Inspect both paths before creating a rule.

### Explore the timeline

The marker follows the latest activity. The table shows decisions from the two minutes ending at the marker. An app disappears when its last decision ages out, even if the connection is still open. Happy receives no closing event.

The graph’s height counts distinct identified applications in that two-minute window. Multiple processes of the same executable count once. The fill shows the share of connections by route. Blue is Direct, red is Block and gray covers the rest. If one app makes 10 of 100 connections through Direct, blue fills 10% of the height. Search filters the table independently. Gaps indicate periods without a recording.

Applying changed rules while recording starts a fresh set of rows. Hover over the dashed line to see the application time. Select an earlier point to inspect the previous decisions. Saving an edit alone leaves the recording intact.

An up arrow marks a completed Happy update. Hover over it to see the previous and installed versions and the local time. If the build changed within the same version, the label shows that version once. The graph and live rows continue across the marker.

Each Windows account picks up the latest update when Happy next starts, within its recording retention period. Manual recording skips these background markers.

- Click or drag to inspect a time. Hold the left button and scroll to move the marker with the time under the pointer. Release the button to keep the time fixed while scrolling. **Go to latest** returns to the moving clock.
- To inspect a period, click the first time, then drag to another time and hold **Shift**. The first marker returns to its original position. Release the mouse before **Shift** to keep both markers. Release **Shift** first to keep only the moving marker. Click the graph again to select a single time.
- The table includes every recorded decision between the markers, including both endpoints and any rule changes. The caption counts each app once across that period. Each point on the graph still shows its own two-minute window.
- The initial view spans 30 minutes. Vertical lines mark each quarter hour in your local time. Use **Ctrl** + scroll or the **+** and **−** keys to zoom in and out, up to one hour. Each zoom step centers the selected time as far as the available history allows. Scroll without **Ctrl** to browse earlier or later times.
- With the graph focused, use **Left** and **Right** to step by a second, or hold **Shift** to step by a minute. **Ctrl + Shift + Left/Right** moves the second marker by a minute. Zoom centers on the midpoint of a selection. **Home** selects the earliest time. **End** returns to the latest activity.

You can scroll through up to 24 hours of retained history. Happy loads recent recordings and rule application times when you first open Logs or when automatic recording starts. Select a time on the graph to see those connections. The live table still follows the latest two minutes. Older files may identify an app only by its executable name.

Placing a marker protects the available recordings starting 15 minutes before it, including every later observation. Moving or resetting the marker gives each released stretch 15 more minutes before normal expiry. **Clear** resets this session’s view and releases the marker. Switching pages keeps the view cleared. Quitting the editor ends its temporary protections. Retained recordings are available again after restart.

### Choose when to record

In **Settings → Logs**, choose a **Recording mode**.

- **When Logs opens** starts recording when you open the page. This is the default. After an automatic pause, returning to Logs starts recording again.
- **Always** starts as soon as the editor runs, even if it starts in the tray. Happy records while connected. Quitting the editor ends recording. This mode sets **Auto-pause** to **Never** and remembers your previous delay.
- **Manual** lets you open saved history without starting a new recording. Select **Start recording** in Logs to begin, including after an automatic pause.

**Auto-pause** starts counting when you switch sections, open a rule, minimize the editor or hide it in the tray. Choose **Immediately**, 1, 5, 10, 15 or 30 minutes, 1 hour, or **Never**. The default is 15 minutes. Returning to Logs before the timer expires cancels the countdown.

In any mode, **Pause** freezes the timeline and stops collection while the VPN continues running. Select **Resume** to record again. Changing sections or recording settings preserves an explicit pause for the rest of the session. Busy periods can leave gaps.

### Manage saved recordings

In **Settings → Logs**, choose how long to **Keep recordings**. The default is one hour. **Keep all** turns off automatic deletion and can use increasing disk space. Happy checks for expired records every minute while the editor is running. A large backlog can take several passes.

**Open folder** opens `%LOCALAPPDATA%\RouteLock\Logs` in File Explorer. If Explorer cannot start, copy the path shown in Happy. Each local hour has a plain-text JSON Lines file, for example `2026\12\21\04.jsonl`. Each line contains a connection decision or a rule application with a timestamp and UTC offset. You can open older files separately.

Happy saves update markers beside that hour’s recording, for example in `04.updates.jsonl`. The same retention and deletion settings apply.

The router operates across the PC. Recordings can include other users’ executable paths, Windows account identifiers (SIDs), process IDs, destinations, routes and connection times. Treat these files as private. Local processes running as the Windows account that enabled the observer can read the same stream.

**Delete recordings** asks for confirmation before removing saved files, including protected history. The current view stays open. Pause recording first if you also want to stop new files appearing.

## Tools

**Connection → Connection diagnostics** shows download and upload speeds on Happy’s Windows adapter. The display updates every second while visible. It includes Direct traffic crossing the adapter. The first sample, a disconnected adapter and counter resets show a dash. These measurements stay in memory.

- **My IP** shows your public address and connection details after a check. Hover over a row to see its label.
- **Check IP and location** or **Refresh** sends one HTTPS lookup to [ipwho.is](https://ipwhois.io/documentation) using current network settings. That service sees the public address used to reach it. Different destinations can use different routes. Happy does not send the local address, route names or rules. Location and coordinates are estimates. Results can include IPv4 or IPv6, time zone, AS number, ISP and organization.
- Click a row or press **1–7** without Ctrl to copy its value to the Windows clipboard. Hold Ctrl to switch to sidebar shortcuts. The copy hints return when you release Ctrl. Copied values can remain in clipboard history.
- Happy keeps the last successful check in memory for **15 minutes**, even if you switch tabs. **Refresh** checks again immediately. Reopening the tool and reaching the time limit send no requests. Happy clears the result when you close the editor, change servers or the default route, resume Windows, or when it detects a network, protection or active routing change.
- **Website check** tests a domain or URL through a selected VPN route. Press **Enter** or choose **Test website** to send an HTTPS request to the host on port 443. It omits the pasted path, cookies, query and fragment, and stops at the first response. An HTTP status means the server answered, even when access was denied. The elapsed time includes starting the test engine and negotiating the connection. Apply pending changes before testing a connected VLESS route. Disconnect Happy before testing a WireGuard route.

### Subscription details

On import or refresh, the route card shows any title, traffic allowance, expiry date, message and suggested refresh interval your provider supplies. Your own route name stays the same. The circle shows the percentage of your allowance remaining, with **∞** for unlimited plans. Hover over it to see usage including uploads and downloads as of the last refresh. Hover over the clock and date to see the local expiry time.

New subscriptions use **Provider schedule**. Happy uses the suggested interval between one hour and seven days, falling back to 24 hours. Existing routes keep their schedule, including **Manual only**. To change it, open **Home → Edit → Automatic subscription refresh**. Happy checks for overdue updates on launch and every minute while running, including in the tray. Routes with the same subscription and registration setting that are due together share one download.

By default, manual and scheduled refreshes use the current connection. Scheduled requests wait while VPNs are paused or the tunnel is starting. Happy retries a temporary connection or DNS failure once. A failed scheduled check waits 30 minutes before trying again. If device registration needs approval, refresh manually.

The selected connection stays pinned, even after a restart. **Using saved settings** means the provider changed or removed that server. The button always shows the number of servers in the latest list. Select it to review the saved server and choose a replacement if needed. The previous settings may stop working if the provider retires them.

If the provider returns HTTP 503, Happy retries once after a short wait unless the provider requests more than five seconds. A failed refresh leaves the saved list intact.

**Account** and **Support** appear for HTTPS links supplied by the provider. Review the destination before opening it in your browser.

### Recover a subscription route

Hover over a subscription refresh error to check the Windows account, router revision and requested route or predicted saved rule when available. A prediction cannot tell you which route actually carried the request. A secure connection error alone does not identify the cause.

If Happy cannot reach a subscription through the VPN that uses it, choose **Home → Choose route** on that VPN. Pick an eligible VLESS route and select **Refresh once** to use the active router’s approved gateway. Only this refresh uses that VPN. The selected server, routing rules and refresh schedule stay the same.

**Direct creates a lasting exception.** Review the provider’s host before choosing **Save rule and refresh**. Once applied, every app running under your Windows account can reach that host outside the VPN, exposing your public IP address. The rule covers all paths on that host. VPNs that cannot handle a one-time retry also require a saved rule. To undo it, remove the **Exact host** rule (or **IP / CIDR** for a numeric address) under your account in **Routing rules** and apply the change.

For an active VLESS subscription, Happy checks the saved server through the approved gateway using the same HTTPS test as **Ping** when the saved settings disappear from the list or the subscription cannot refresh through its own VPN. A burst of router timeouts can also trigger a check of your default VPN, at most once every 15 minutes. Three failed checks at least 30 seconds apart trigger a warning on the route. Timeouts, refused connections and failed tunnels count. A successful check clears the warning.

Open the server list to review alternatives. If the saved server disappeared, Happy can suggest a replacement with the same name when that name is unique in both lists. Check the server details before choosing **Use server**. Happy never switches servers automatically. [Windows approval](#windows-approval) may be required to activate your choice.

## Subscription privacy

Routes marked **VLESS · Xray** use the bundled Xray engine for VLESS TCP / REALITY links with a supported FinalMask TCP fragment setting. Happy selects the engine automatically. Happy reads the original link from the encrypted route. Existing subscriptions need no reimport. Other transport settings may require a different client. A route that cannot be compiled prevents activation.

The main router keeps the routing rules and Windows tunnel. The Xray helper receives a separate encrypted loopback connection for each selected compatibility route. The helper connects back to the router over an authenticated loopback socket restricted to its configured gateway and port. It has no additional Happy firewall exception. Pausing VPNs stops the helper. If either engine exits unexpectedly, the service restarts the pair subject to the trial retry limit. This can temporarily interrupt other connections.

When a provider explicitly requires device registration, Happy asks before retrying with a device ID. Approving can occupy a slot on your subscription. The ID is derived from a random installation key and the provider’s HTTPS host and port. The key is shared across Windows accounts on this PC. Happy sends no PC name, hardware serial number or identifier from another app. The provider still sees normal network information such as the source IP, subscription request and client name.

The ID is reused on manual and scheduled refreshes for each approved route. To withdraw permission, open **Home → Edit**, clear **Send device ID on refresh** and save. Happy will ask before sending the ID again for that route. Keep your subscription URL private.

## Build a routing policy

**Routing rules → Add rule** accepts an executable, domain, IP or CIDR range. **Import list** takes one match per line using the same type and route. Choose a VPN route, Direct or Block. Direct uses the ordinary internet connection and exposes that public IP. Select a full executable path for a direct app rule. An app name alone is available for VPN and block rules.

**Rule scope** starts at **Global**. Choose a Windows account to add an override. For example, add a Global rule for a shared browser, then add the same path under Alice with a different route. Bob keeps the Global route. You can also scope domain, host, network and imported rules. Subscriptions are shared. Automatic route switches apply within their account. A custom group’s switch covers every member, even when the group spans scopes. Unknown shares Global’s switches.

Happy checks the account’s destination rules, Global destinations, the account’s app rules and Global apps, in that order. Within each scope, **Exact host** wins over domain suffixes. The longest domain suffix or network prefix wins. Full paths take precedence over executable names. Unmatched traffic uses the account’s default, which normally follows Global. If Windows cannot identify the process account, only Global rules and the Global default apply. Removing a VPN changes every rule that selected it to Block, including account defaults. There is no automatic failover to a different route.

When the top banner offers **Update router**, choose it there or in **Logs**. Confirm the brief interruption and approve the Windows prompt. Happy keeps the active configuration and pause state. If **Apply changes** appears afterward, review the saved edits and apply them separately.

For example, choose a default VPN, route `example.org` through a second route, and use Direct for a single local app. A more specific rule for `private.example.org` can use a third route. These examples are illustrative. New installations contain no routes or exceptions.

When the router is running, use **Apply changes** in the top banner to apply edits. Existing connections are interrupted when the engine restarts. If a second editor changes the shared settings during approval, review the new settings and try again. A valid update with more than 10,000 rules, more than 10,000 account defaults or a request larger than 2 MiB needs Windows approval even with rule access enabled.

### Organize rules

**Routing rules** starts with your personal rules grouped by route. Click a heading to expand or collapse it. Search looks inside collapsed groups. Choose **New group** and give it a name. Assign rules in the rule editor or edit the group to move several rules at once. **Select visible** only selects matches in the current search.

Each group has an **On/Off** switch. **Off** skips every rule in that group, including matches hidden by search. The rules stay saved, searchable and editable. Switching off a subscription also pauses daily checks. The switch on a **By route** group covers only the personal rules shown under that route. It leaves custom groups, subscriptions and the default route alone.

Other matching rules take over, then the default route. For example, turning off a group that blocks a site could let a Direct rule match it. When protection is running, choose **Apply changes** in the top banner to activate all pending changes together. This can briefly interrupt connections. Otherwise, saved settings take effect the next time you turn protection on.

Use the pencil to rename a group or change its membership. A group can include different destinations, apps and routes. Moving rules keeps their priority and adopts the destination group's switch. Removing a group returns its rules to their automatic route groups. You can also assign rules to a group in the rule editor or when importing a list.

### Ad blocking

**Ad blocking** offers seven optional lists. Advertising and Privacy use [V2Fly](https://github.com/v2fly/domain-list-community), [RU AdList](https://github.com/easylist/ruadlist), [AdGuard](https://github.com/AdguardTeam/AdguardFilters) and [EasyPrivacy](https://github.com/easylist/easylist). VPN privacy offers [UnRKN](https://github.com/UnRKN/ru-blocklist) Standard and Extended. **These can block entire services**, including banking, Yandex, Ozon and Gosuslugi. Review the domains before enabling either list.

Choose **Install** to download a preview, or **Custom lists → Add list** to paste domains or supply a public GitHub raw or release file URL. Pasted lists are local snapshots. Happy understands domain names, domain: and full: entries, simple hosts records and whole-domain filters such as `||example.org^`. It skips browser-specific rules, paths, wildcards, modifiers and exceptions. Blocking a whole domain can affect every app and cannot remove ads delivered alongside content on the same host.

Confirm **Install** to save a list. Use its switch to pause or resume it, **Manage** to inspect or remove it, or the refresh button to check for updates. Enabled subscriptions can check daily and updates wait for review. **Apply changes** activates all saved edits together while protection is on. Blocking lists are managed separately from Routing rules. Personal domain and exact host rules take priority, then blocking lists, then ordinary subscriptions. To allow a site, add a personal rule for its domain or exact host through the desired route.

**Ad blocking → Spotify** manages a separate portable copy of [BurntSushi](https://github.com/OpenByteDev/burnt-sushi/releases/latest). **Install** and **Update** contact GitHub for the latest stable release and verify its size and SHA-256 checksum before saving it. This checks the file against GitHub’s release metadata. Use **Start** only if you trust this third-party app to modify Spotify while it runs. It runs independently of Happy and protection. Use BurntSushi’s own tray icon to exit before updating or removing it. **Remove** deletes only Happy’s managed executable and its release record. Other copies stay in place.

### Subscribe to domains

Choose **Routing rules → Subscribe**. Enter one or more categories from the [V2Fly community list](https://github.com/v2fly/domain-list-community), or choose a public GeoSite or text file on GitHub. V2Fly downloads are checked against the release checksum. Regional presets are optional. A preset simply fills in the source and category for review.

**Routing link** decodes a routing link locally and reads its DirectSites domains and GeoSite categories. The preview shows where the data will come from. IP ranges, GeoIP, DNS, block, proxy and other settings are excluded. Happy can also subscribe to a public GitHub release or raw.githubusercontent.com file. For a plain text file, use one domain per line, prefix exact hosts with **full:** and use # for comments. For a one-time paste, use **Import list** on the routing page.

Preview, filter and check the domains, then choose a name and a route. Only exact hosts and domains including subdomains are supported. Whole top-level domains, regular expressions and keyword matches are skipped to keep subscriptions narrow. Add top-level domains yourself if needed. A Direct subscription sends matching connections from any app outside the VPN, exposing your ordinary public IP. The source is maintained by a third party. Review the contents before saving.

Personal domain rules cover their whole subtree even when an imported match is more specific. Personal exact hosts cover only the named host. For overlaps between subscriptions, the first list owns identical matches. Otherwise the usual exact-host and domain specificity rules apply. Removing or disabling a list or a personal exception can reveal a different match underneath. The lists and all personal rules together must fit the existing 10,000-rule and 2 MB update limits.

### Review updates

Daily checking runs in the desktop app, including in the tray. It checks at launch if due, then roughly every 24 hours. The router alone does not download updates. Use the refresh icon to check earlier. A banner inside Happy offers **Review** when entries change. Inspect additions and removals, then **Approve update**, **Skip this update** or cancel. A failed check leaves the previous list in place. The locally encrypted inbox keeps pending changes between sessions.

Select **Trust future updates to this list** when adding, managing or approving a list to save future changes without review. This applies only to that list. A publisher can add new domains to your chosen route, including Direct. Clear the checkbox in the list settings to require review again. Disabled lists do not accept updates automatically.

Approval saves the subscription for the whole PC. Choose **Apply changes** in the top banner to activate all pending edits together, including edits from other accounts. This briefly interrupts existing connections. Turning protection back on also uses saved settings. **Manage subscription** lets you change the route, switch off daily checks, disable the group or unsubscribe.

### Choose apps by name

In **Routing rules → Add app**, search by name, initials or executable. Use ↑ and ↓ to move and Enter to select. You can also click a result. Choose **Running** to focus on open apps. Launch a missing app yourself and press the refresh button in the picker. The same search is available in **Add rule → App**.

Check each file you want, choose a route and save. **Selected** shows the files you have checked across searches. Each file becomes an independent rule that you can edit or remove later. To change an existing rule, edit it in **Routing rules**. Use **Apply changes** in the top banner to update a running router.

One path covers all processes using that executable. **Related files** suggests nearby programs with matching product or publisher information. Suggestions can include unrelated tools and may miss helpers. Only select the ones you recognize. A shared executable can carry traffic for multiple apps. Launching a program from another app does not make it inherit the first app's rule.

**Advanced · .exe** lets you browse for one or several files or type a path. If an app moves to a versioned folder after an update, edit its rule and replace the old path. A moved executable will follow the other matching rules or the default until you update it.

**All scopes** filters the app list by installation location. Choose **Global** to include shared and unknown locations, **Unknown** to narrow the list, or an account for that profile’s apps. This filter leaves the **Rule scope** unchanged. Happy uses the account that runs the process for routing.

The picker uses accessible processes, shortcuts, app registrations, package manifests and saved paths. Other profiles can restrict access. Restart Happy to refresh the Windows profile list. URL shortcuts, protected processes and some launcher-based games may be missing. Discovery runs in memory. Only the matches you save become part of your policy.

## Browser connectivity

If a browser reuses a temporary address from an older router version, a page or one of its resources may fail to load. When **Apply DNS update** appears in the top banner, you can use it to migrate the address pool.

Reload affected tabs with **Ctrl+Shift+R**. If an app still has old addresses, fully close and reopen that app. You can leave Chrome's local network permission unchanged. Old addresses in `198.18.0.0/16` and `fc00:726c::/32` are rejected before user rules. The router now reserves `198.19.0.0/16` and `2001:2:0:726c::/64` for temporary addresses. Avoid using these ranges for private networks.

## If a site shows a connection reset

Open **Connection → Connection diagnostics** during a session. The router counts missing temporary addresses, DNS errors, permission errors, resets and timeouts for the whole PC. Compare counts before and after the error. Other programs can affect them, and some failures produce no counter. The active status file holds numbers alongside the usual router status. The app keeps the latest counts in memory until the next session or until you close it. The diagnostic feature never saves error text, hostnames or IP addresses.

If **Stale IPs** rises, fully close and reopen the affected browser to request fresh addresses. A browser can hold an address from a previous router instance. The router refuses an unknown temporary address. A stale address that has already been reused for a different site can also cause errors. Restart the browser when changing VPN apps or clearing the cache.

**Connection → Remember temporary addresses across sessions** lets the engine recover hostnames after a restart. It applies the current rules to each new connection. This option is off on new installations. When enabled, it saves a machine-wide mapping between hostnames and synthetic addresses in **Program Files → RouteLock → Private → mappings-v2.db**. The update keeps the old **mappings.db** separate for rollback. System and Windows administrators can read these files. The databases are separate from the encrypted routes and can reveal sites you used. They stay after a trial ends. Normal DNS result storage is disabled. Local route probes do not use the service database.

To stop storing mappings, turn the option off and apply the change if the router is running. To delete both versions of the mappings, use **Clear address cache** while Happy is off and approve Windows elevation. This leaves browser and system DNS caches alone. Saving a preference or clearing the files never starts a trial.


## First connection

1. From the PC itself, test the default route and locate Emergency Unlock. Disconnect any other full-tunnel VPNs. Avoid remote-only administration.
2. Switch **ON** for persistent protection. The first activation or a change to VPN settings requires Windows approval. The router installs the lockdown rules before it connects. If the connection fails, traffic can remain blocked until the router recovers or you switch off.
3. If you want a temporary check instead, choose **Connection → Optional 2-minute test** while off. The banner shows the countdown. The test removes temporary filters and returns to ordinary networking after two minutes unless you choose **Stay connected** during the test. Closing the editor leaves the countdown running.
4. Verify browsing, DNS, IPv6, work sites, Direct exceptions, reboot and recovery with non-sensitive traffic before relying on this setup. A failed VPN route has no automatic fallback to another route or Direct.

## Boundaries and privacy

- This is experimental software. Filter validation in an aborted transaction and mock route tests do not prove leak prevention on your PC. Test changes with non-sensitive traffic first. The filter is intended for ordinary Windows desktop traffic. It can disrupt LAN devices, virtual machines, WSL, other VPNs and forwarded traffic. Hypervisor traffic, other privileged software and kernel drivers are not covered by a tested isolation guarantee.
- Use Windows system DNS for domain matching. The router returns synthetic answers to A and AAAA questions and maps connections back to hostnames. Custom encrypted DNS, browser DNS caches, embedded proxies and connections made by IP can skip a hostname rule. Disable custom browser Secure DNS if applicable and restart browsers after policy changes. Set IP rules as well for work systems reached directly by address. Hostnames do not imply matching every IP behind a CDN. Other DNS query types may be rejected.
- The router can use Cloudflare DNS over HTTPS outside the VPN for direct lookups and VPN endpoint names. The router has both Cloudflare addresses available for connection failures. No Windows DNS setting changes are needed. VLESS sends matched domain names through the chosen route. WireGuard name resolution uses the first DNS IP in the route via that endpoint, or 1.1.1.1 through it if omitted. Restrictive AllowedIPs may make external DNS unreachable. Supply an appropriate internal resolver for private names.
- All Windows users can read the shared routes, keys, subscription URLs and policy backups. The activated service config is encrypted for the machine in an administrator-only directory. The working engine receives its settings through a pipe. Protect copied links and clipboard history. No personal keys are bundled in the source or installation package.

## Engine versions and notices

Happy bundles the country and region flags from [Twemoji 17.0.3](https://github.com/jdecked/twemoji/tree/v17.0.3/assets/72x72) by Twitter and the Twemoji contributors under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/). These images are included unchanged and work offline.

The routing engine is the standalone sing-box v1.14.9 Windows x64 executable from the [upstream release](https://github.com/SagerNet/sing-box/releases/tag/v1.14.9). [Corresponding upstream source](https://github.com/SagerNet/sing-box/tree/v1.14.9) and the [GNU GPL](https://www.gnu.org/licenses/gpl-3.0.html) are available online. The release license notice is included in the app folder. The engine is invoked as a separate process.

The original release ZIP had SHA-256 51fe912f6b357aca1863a747e9e521603c922fdc1557eecbef5f1271186c76f1. Happy checks its engine and native helper against pinned hashes. The custom Happy binaries are locally built and unsigned.

The compatibility engine is the unmodified Windows x64 executable from the [Xray-core v26.10.31 release](https://github.com/XTLS/Xray-core/releases/tag/v26.10.31). Its [source code](https://github.com/XTLS/Xray-core/tree/v26.10.31) is available under the Mozilla Public License 2.0. See LICENSE-Xray.txt in the app folder. The Windows ZIP SHA-256 was 2e04a9995a6f2ad1b28c0bb25c708ecb2695e43a1c9c7889c4b6ac2b48cf7a6a. The Xray executable SHA-256 is d5b558191cccb1e92a5772b68b8cab67717b26f634b0f15153215f65ae982a7e.
