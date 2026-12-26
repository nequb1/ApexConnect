# ApexConnect v6.0.2

Проверка доступности и замер скорости выводятся отдельно. Короткий прямой замер не гарантирует воспроизведение в 4K. Низкая скорость сама по себе больше не запускает перебор режимов при старте. Ручной подбор WS временно перезапускает сетевой движок.

Полностью самостоятельное приложение с графическим интерфейсом (WPF, Windows 10/11) в одном файле (`ApexConnect.exe`) и установщиком (`ApexConnectSetup.exe`) для запуска **Apex Legends (Steam)**, а также стабильной работы **YouTube, Discord и Telegram** без полноценного VPN и сторонних программ.

## Ключевые возможности
1. **Новое DPI-ядро `winws2.exe` (Flowseal/zapret-discord-youtube 2.0.0 + Lua)**:
   - Встроенные `winws2.exe` v1.0.7, Lua-движок (`wssize-compensate.lua`, `wssize-retry.lua`, `zapret-antidpi.lua`, `quic-upgrade.lua`), `WinDivert64.sys`, `cygwin1.dll`, `.bin`-пакеты и **24 актуальные стратегии** (`FAKE TLS AUTO`, `ALT`..`ALT14`, `FAKE TLS AUTO ALT4`, `SIMPLE FAKE`, `EXP`, `Standard`).
   - **Профиль `GooglevideoWS` (`wssize`) с автоподбором режима** (`ws-disorder`, `ws-fake`, `ws-disorder2`, `disabled`) специально против зависаний видеопотока `googlevideo.com`.
   - **Авто и Ручной конструктор `HYBRID`**: объединение рабочей стратегии для Discord и рабочей стратегии для YouTube в один обход с автоматическим переносом необходимых `--blob` и `--lua-init`.
   - **Защита от фризов ПК (`WinDivert` / `0x133`)**: переключение стратегий перезапускает только `winws2.exe` без многократной выгрузки ядерного драйвера `WinDivert64.sys`; живой статус `YT / DS` с пингом отображается на главном экране.
   - **Совместимость с EA Javelin Anticheat**: при запуске **Apex Legends** `WinDivert` автоматически выгружается, а после выхода из игры — возвращается в работу.
2. **База сайтов (Zapret vs VPN) и свои домены**:
   - Встроенный каталог из **103 популярных сервисов** с поиском, фильтрами и понятной маркировкой (`ZAPRET`, `НУЖЕН VPN / ПРОКСИ`, `РФ / ПРЯМОЙ`).
   - Управление пользовательскими доменами (`list-general-user.txt` и `list-exclude-user.txt`) прямо в интерфейсе с сохранением списков при обновлении движка.
2. **Встроенный User-Mode DPI Proxy (`TlsFragmentProxy`, `127.0.0.1:18080`)**:
   - Работает полностью в пространстве пользователя (HTTP CONNECT + SOCKS5 + `/apex.pac`) без драйверов ядра, безопасен во время работы EA Javelin.
   - При активном движке без внешнего прокси YouTube и Discord используют DIRECT в PAC. Переключатель QUIC сохраняет имеющиеся настройки Chrome и Edge. Политики DNS и TLS не меняются. Значения от прежних версий без отметки владельца остаются на месте.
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
- **[bol-van/zapret](https://github.com/bol-van/zapret)** (`MIT License`, `Copyright (c) 2016-2026 bol-van`) — движок `winws2.exe`.
- **[Flowseal/tg-ws-proxy](https://github.com/Flowseal/tg-ws-proxy)** (`MIT License`, `Copyright (c) 2026 Flowseal`) — принцип MTProto -> WebSocket маршрутизации Telegram и CF-пула.
- **[basil00/WinDivert](https://github.com/basil00/WinDivert)** (`LGPL-3.0 / GPL-2.0 / MPL-2.0`) — немодифицированные `WinDivert.dll` и `WinDivert64.sys`.
- **[Cygwin](https://cygwin.com/)** (`GPL-3.0-or-later with Cygwin exception`) — немодифицированная `cygwin1.dll`, требуемая для `winws2.exe`.
