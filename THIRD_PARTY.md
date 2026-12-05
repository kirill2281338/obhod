# Сторонние компоненты

«обход» — оболочка над чужими открытыми проектами. Их код не входит в этот репозиторий и распространяется по лицензиям авторов.

| Компонент | Как используется | Где взят | Лицензия |
|---|---|---|---|
| zapret-discord-youtube (Flowseal) | готовые комплекты стратегий и списки доменов; скачиваются с GitHub отдельно | https://github.com/Flowseal/zapret-discord-youtube | см. файл LICENSE в репозитории |
| zapret / winws (bol-van) | `winws.exe` внутри zapret-discord-youtube | https://github.com/bol-van/zapret | MIT |
| zapret2 / winws2 (bol-van) | движок `winws2.exe` и Lua-скрипты в комплекте Flowseal 2.x | https://github.com/bol-van/zapret2 | см. лицензию в репозитории автора |
| WinDivert (basil00) | драйвер `WinDivert64.sys` и `WinDivert.dll` внутри zapret | https://github.com/basil00/WinDivert | LGPL-3.0 или GPL-2.0 (на выбор) |
| tg-ws-proxy (Flowseal) | прокси для Telegram, скачивается с GitHub | https://github.com/Flowseal/tg-ws-proxy | см. файл LICENSE в репозитории |
| Xray-core (XTLS) | ядро VPN, скачивается по кнопке | https://github.com/XTLS/Xray-core | MPL-2.0 |
| sing-box (SagerNet) | режим «весь трафик» (TUN), скачивается по кнопке | https://github.com/SagerNet/sing-box | GPL-3.0-or-later |
| .NET 10 Desktop Runtime (Microsoft) | среда выполнения, скачивается с сайта Microsoft | https://dotnet.microsoft.com | MIT |
| Simple Icons | логотипы сервисов (`src/app/BrandIcons.cs`) | https://simpleicons.org | CC0-1.0 |
| Oswald, Manrope | шрифты интерфейса и установщика | https://fonts.google.com | SIL Open Font License 1.1 |

Названия и логотипы сервисов принадлежат их владельцам и используются только для обозначения.

## Что входит в установщик 1.2.0

- Публичный `obhod-setup.exe` собирается без `-ZapretDir`: во вложенном архиве только `app/obhod.exe`. Установщик не содержит движки Zapret, WinDivert, прокси для Telegram или VPN-ядра. Шрифты и ресурсы интерфейса остаются встроенными в приложение и установщик.
- «обход» скачивает сборки сетевых компонентов из указанных выше проектов. При первичной загрузке комплекта Flowseal используется зафиксированная версия с проверкой SHA‑256; сохраняя или распространяя архивы отдельно, сохраняйте лицензии и уведомления их авторов.
- Если вы самостоятельно собираете установщик с `-ZapretDir`, его состав отличается от публичного релиза. Проверьте лицензии и уведомления о правах для каждого включённого компонента.
