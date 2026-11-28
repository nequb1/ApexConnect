# ApexConnect

Полностью самостоятельное приложение с графическим интерфейсом (WPF, Windows 10/11) в одном файле (`ApexConnect.exe`) для запуска **Apex Legends (Steam)**, а также работы **YouTube, Discord и Telegram** в России без полноценного VPN и без необходимости скачивать/запускать сторонние программы (`zapret` или `TG WS Proxy`).

## Как это работает
1. **Встроенный DPI-движок (`EmbeddedZapretEngine`)**:
   - Необходимые компоненты (`winws.exe`, `WinDivert64.sys`, `cygwin1.dll`, `.bin` и списки доменов) упакованы внутрь `ApexConnect.exe` (ресурс `zapret_bundle.zip`) и при запуске автоматически распаковываются в `%LocalAppData%\ApexConnect\engine\`.
   - Поддерживает 22 встроенных профиля Zapret (`FAKE TLS AUTO`, `ALT`, `ALT2`..`ALT13`, `SIMPLE FAKE`, `EXP`, `Standard`) для **YouTube** и **Discord** (обновления + UDP-голос) с автоматическим перебором и сменой стратегии при сбое.
   - **Совместимость с EA Javelin Anticheat**: при запуске **Apex Legends** встроенный драйвер `WinDivert` автоматически выгружается, чтобы античит не блокировал игру, а после выхода из Apex Legends — возвращается в работу.
2. **Встроенный User-Mode DPI Proxy (`TlsFragmentProxy`, `127.0.0.1:18080`)**:
   - Работает полностью в пространстве пользователя (HTTP CONNECT + SOCKS5 + `/apex.pac`) без драйверов ядра, безопасен во время работы EA Javelin.
   - Использует DNS-over-HTTPS (Cloudflare / Google) и автоматический failover стратегий фрагментации TLS `ClientHello` / запасного пула прокси.
3. **Встроенный Telegram WS Proxy (`TelegramWsProxy`, `127.0.0.1:1443`)**:
   - Локальный MTProto-прокси с `dd`-секретом и поддержкой `obfuscated2` (`DC203` и классические DC).
   - Автоматический failover между прямым WebSocket (`kws*.web.telegram.org/apiws`) и актуальными доменами Cloudflare Proxy (`cfproxy-domains.txt`) с сохранением последнего рабочего маршрута, плюс кнопка подключения Telegram Desktop в 1 клик (`tg://proxy?...`).
4. **Диагностика узлов и управление DNS / `hosts` / Javelin**:
   - Проверка 12 узлов (Apex/Respawn/EA/Split, Steam, YouTube, Discord, Telegram), поиск конфликтов (сторонний `WinDivert`, `GoodbyeDPI`, `Riot Vanguard`), настройка `SCHANNEL\ManualCredValidation` и восстановление EA Javelin.

## Сборка
Требуется только встроенный в Windows .NET Framework 4.x (`csc.exe`):
```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
```
Готовый файл со встроенной иконкой (`assets\ApexConnect.ico`) и ресурсами (`assets\zapret_bundle.zip`): `build\ApexConnect.exe`.
