# ApexConnect v2.5

Полностью самостоятельное приложение с графическим интерфейсом (WPF, Windows 10/11) в одном файле (`ApexConnect.exe`) и установщиком (`ApexConnectSetup.exe`) для запуска **Apex Legends (Steam)**, а также стабильной работы **YouTube, Discord и Telegram** без полноценного VPN и сторонних программ (`zapret` или `TG WS Proxy`).

## Ключевые возможности v2.5
1. **Встроенный DPI-движок (`EmbeddedZapretEngine`) с гибридным синтезом (`HYBRID`)**:
   - Компоненты **Flowseal/zapret-discord-youtube 2.0.0** (`winws2.exe`, `lua\*.lua`, `WinDivert64.sys`, `cygwin1.dll`, `.bin` и списки доменов) упакованы внутрь `ApexConnect.exe` (`zapret_bundle.zip`) и распаковываются в `%LocalAppData%\ApexConnect\engine\`.
   - 24 встроенных профиля Zapret 2.0.0 (`FAKE TLS AUTO`, `ALT`, `ALT2`..`ALT14`, `FAKE TLS AUTO ALT4`, `SIMPLE FAKE`, `EXP`, `Standard`) + **автоматический и ручной синтез `HYBRID`-стратегий** + **Lua-профиль `GooglevideoWS` (`wssize-compensate.lua` / `wssize-retry.lua`)** против зависаний видеопотока `googlevideo.com`.
   - **Защита от фризов (`WinDivert`)**: при переключении и подборе стратегий перезапускается только `winws.exe` без многократной выгрузки ядерного драйвера `WinDivert64.sys`.
   - **Совместимость с EA Javelin Anticheat**: при запуске **Apex Legends** `WinDivert` автоматически выгружается, а после выхода из игры — возвращается в работу.
2. **Встроенный User-Mode DPI Proxy (`TlsFragmentProxy`, `127.0.0.1:18080`)**:
   - Работает полностью в пространстве пользователя (HTTP CONNECT + SOCKS5 + `/apex.pac`) без драйверов ядра, безопасен во время работы EA Javelin.
   - При активном `winws` трафик YouTube/Discord автоматически разгружается напрямую через `DIRECT` в `apex.pac`, а политика браузеров отключает QUIC/Kyber (`QuicAllowed=0`, `PostQuantumKeyAgreementEnabled=0`) для стабильной загрузки видео.
   - Использует DNS-over-HTTPS (Cloudflare / Google) и автоматический failover на пул запасных прокси и фрагментацию TLS `ClientHello`.
3. **Встроенный Telegram WS Proxy (`TelegramWsProxy`, `127.0.0.1:1443`)**:
   - Локальный MTProto-прокси с поддержкой `dd`/`ee`-секретов и `obfuscated2` (`DC203` и классические DC).
   - Автоматический failover между прямым WebSocket (`kws*.web.telegram.org/apiws`) и доменами Cloudflare Proxy (`cfproxy-domains.txt`), прогрев/автопереключение по пингу, плюс подключение Telegram Desktop в 1 клик (`tg://proxy?...`).
4. **Диагностика, исключения Windows Defender и автообновление**:
   - Проверка 12 узлов (Apex/Respawn/EA/Split, Steam, YouTube, Discord, Telegram), поиск конфликтов (сторонний `WinDivert`, `GoodbyeDPI`, `Riot Vanguard`), настройка `SCHANNEL\ManualCredValidation`, добавление в исключения Windows Defender и тихое автообновление с GitHub Releases.

## Сборка
Требуется встроенный в Windows .NET Framework 4.x (`csc.exe`):
```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\installer\build_installer.ps1
```
Готовые артефакты: `build\ApexConnect.exe` и `build\ApexConnectSetup.exe`.

## Лицензия и первоисточники (Open Source)
Исходный код **ApexConnect** полностью открыт и распространяется по лицензии **[MIT License](LICENSE)**.  
В проекте использованы компоненты, стратегии и наработки следующих открытых проектов (полные тексты лицензий и копирайты — в **[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)**):

- **[Flowseal/zapret-discord-youtube](https://github.com/Flowseal/zapret-discord-youtube)** (`MIT License`, `Copyright (c) 2024-2026 Flowseal`) — стратегии DPI-обхода (`presets.tsv`), списки доменов и `.bin`-пакеты.
- **[bol-van/zapret](https://github.com/bol-van/zapret)** (`MIT License`, `Copyright (c) 2016-2026 bol-van`) — движок `winws.exe`.
- **[Flowseal/tg-ws-proxy](https://github.com/Flowseal/tg-ws-proxy)** (`MIT License`, `Copyright (c) 2026 Flowseal`) — принцип MTProto -> WebSocket маршрутизации Telegram и CF-пула.
- **[basil00/WinDivert](https://github.com/basil00/WinDivert)** (`LGPL-3.0 / GPL-2.0 / MPL-2.0`) — немодифицированные `WinDivert.dll` и `WinDivert64.sys`.
- **[Cygwin](https://cygwin.com/)** (`GPL-3.0-or-later with Cygwin exception`) — немодифицированная `cygwin1.dll`, требуемая для `winws.exe`.
