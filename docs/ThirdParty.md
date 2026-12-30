# Third-party components

The MIT license in LICENSE applies to Happy's original code. The following components retain their own terms.

| Component | Distribution and notices |
| --- | --- |
| [sing-box v1.14.9](https://github.com/SagerNet/sing-box/releases/tag/v1.14.9) | Happy’s modified Windows build reads process owner SIDs, matches executable paths and names without regard to case, avoids stale socket ownership and reports structured routing decisions. See LICENSE-sing-box.txt and GPL-3.0.txt. [Upstream source](https://github.com/SagerNet/sing-box/tree/v1.14.9) and [Happy changes and build instructions](../src/Router/Build.ps1). |
| [Xray-core v26.10.31](https://github.com/XTLS/Xray-core/releases/tag/v26.10.31) | Unmodified standalone engine. See LICENSE-Xray.txt (MPL 2.0) and LICENSE-Wintun.txt. [Source for this version](https://github.com/XTLS/Xray-core/tree/v26.10.31) |
| [Cal Sans](https://github.com/calcom/sans), [SN Pro](https://fonts.google.com/specimen/SN+Pro), [JetBrains Mono](https://github.com/JetBrains/JetBrainsMono) | SIL Open Font License. Full texts are embedded in Happy and available in Settings → Licenses. |
| [Twemoji 17.0.3](https://github.com/jdecked/twemoji/tree/v17.0.3/assets/72x72) | Unchanged flag images by Twitter and the Twemoji contributors, [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/). |
| [Microsoft .NET Desktop Runtime 10.0.16](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) | Microsoft’s Windows x64 redistributable is included in setup. [Distribution terms](https://github.com/dotnet/core/blob/main/LICENSE.TXT) |
| [Inno Setup 7.1.1](https://jrsoftware.org/isinfo.php) | Setup and uninstall programs built with Inno Setup. [License](https://github.com/jrsoftware/issrc/blob/is-7_1_1/license.txt) |
| [Zapret 2](https://github.com/bol-van/zapret2/tree/038c97e5819df10f8e8c22a2f1fffe57f2f7379b), [Flowseal 2.0.0](https://github.com/Flowseal/zapret-discord-youtube/releases/tag/2.0.0) and [WinDivert](https://reqrypt.org/windivert.html) | Optional Windows helper for Direct connections. Happy downloads selected runtime files from the Flowseal archive and the matching automatic strategy script from Zapret 2. See the linked projects for source and license terms. |

Zapret, provider subscriptions, optional filter data and the optional Spotify companion are downloaded separately when requested.
