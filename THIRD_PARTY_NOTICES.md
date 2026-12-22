# Third-Party Notices & Licenses

ApexConnect is an open-source project licensed under the **MIT License** (see [LICENSE](LICENSE)).  
It incorporates, builds upon, or redistributes components and strategies from the following open-source projects, whose copyrights and license notices are gratefully preserved below:

---

## 1. zapret-discord-youtube (Flowseal)
- **Repository:** https://github.com/Flowseal/zapret-discord-youtube
- **Used components:** Curated DPI bypass presets (`presets.tsv`, 24 profiles from v2.0.0), Lua anti-DPI / `GooglevideoWS` (`wssize`) scripts (`lua/*.lua`), domain hostlists (`list-general.txt`, `list-google.txt`, `list-exclude.txt`, `ipset-exclude.txt`), and payload binaries (`.bin`).
- **License:** MIT License
- **Copyright:**  
  `Copyright (c) 2016-2026 bol-van`  
  `Copyright (c) 2024-2026 Flowseal`

```text
MIT License

Copyright (c) 2016-2026 bol-van
Copyright (c) 2024-2026 Flowseal

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

---

## 2. zapret (bol-van)
- **Repository:** https://github.com/bol-van/zapret
- **Used components:** `winws2.exe` (unmodified zapret2 DPI bypass binary bundled in `assets/zapret_bundle.zip`).
- **License:** MIT License
- **Copyright:** `Copyright (c) 2016-2026 bol-van`

---

## 3. tg-ws-proxy (Flowseal)
- **Repository:** https://github.com/Flowseal/tg-ws-proxy
- **Used components:** MTProto -> WebSocket (`wss://kws*.web.telegram.org/apiws`) and Cloudflare Proxy routing design, re-implemented natively in C# inside `src/Services/TelegramWsProxy.cs`.
- **License:** MIT License
- **Copyright:** `Copyright (c) 2026 Flowseal`

```text
MIT License

Copyright (c) 2026 Flowseal

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

---

## 4. WinDivert (`WinDivert.dll`, `WinDivert64.sys`)
- **Repository & Source Code:** https://github.com/basil00/WinDivert
- **Author:** basil00 (`reqrypt.org/windivert.html`)
- **Used components:** Unmodified official signed WinDivert library and kernel driver bundled in `assets/zapret_bundle.zip` as required by `winws2.exe`.
- **License:** Dual/Triple-licensed under your choice of **GNU LGPL v3**, **GNU GPL v2**, or **MPL 2.0** (https://www.gnu.org/licenses/lgpl-3.0.html).
- In compliance with LGPLv3/GPLv2, WinDivert binaries are distributed unmodified and full upstream source code is publicly available at https://github.com/basil00/WinDivert.

---

## 5. Cygwin Runtime (`cygwin1.dll`)
- **Website & Source Code:** https://cygwin.com/ / https://cygwin.com/git.html
- **Used components:** Unmodified `cygwin1.dll` runtime required by `winws2.exe` inside `assets/zapret_bundle.zip`.
- **License:** **GNU GPL v3 or later with the Cygwin Linking Exception** (see https://cygwin.com/licensing.html).
- Source code for the Cygwin DLL is publicly available at https://cygwin.com/git.html.
