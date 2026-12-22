using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace ApexConnect.Services
{
    public enum SiteBypassMode
    {
        Zapret,
        VpnOrProxy,
        Direct
    }

    public sealed class SiteCatalogEntry
    {
        public string Domain { get; set; }
        public string Name { get; set; }
        public string Category { get; set; }
        public SiteBypassMode Mode { get; set; }
        public string Note { get; set; }
        public string[] ExtraDomains { get; set; }
    }

    public static class SiteCatalogService
    {
        private static readonly string ListsDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ApexConnect",
            "engine",
            "lists");

        private static readonly string UserIncludePath = Path.Combine(ListsDir, "list-general-user.txt");
        private static readonly string UserExcludePath = Path.Combine(ListsDir, "list-exclude-user.txt");
        private static readonly string BuiltInGeneralPath = Path.Combine(ListsDir, "list-general.txt");
        private static readonly string BuiltInGooglePath = Path.Combine(ListsDir, "list-google.txt");
        private static readonly string BuiltInExcludePath = Path.Combine(ListsDir, "list-exclude.txt");

        private static readonly SiteCatalogEntry[] CatalogEntries =
        {
            // Видео и стриминг — Zapret
            E("youtube.com", "YouTube", "Видео и стриминг", SiteBypassMode.Zapret, "ТСПУ режет SNI/TLS и QUIC; работает через Zapret + откл. QUIC", "youtu.be", "googlevideo.com", "ytimg.com"),
            E("twitch.tv", "Twitch", "Видео и стриминг", SiteBypassMode.Zapret, "Стримы/чат/плеер работают через Zapret или прокси", "ttvnw.net", "jtvnw.net"),
            E("kick.com", "Kick", "Видео и стриминг", SiteBypassMode.Zapret, "Стриминговая платформа (Cloudflare), обход через Zapret"),
            E("vimeo.com", "Vimeo", "Видео и стриминг", SiteBypassMode.Zapret, "Заблокирован по SNI, открывается через Zapret", "vimeocdn.com"),
            E("dailymotion.com", "Dailymotion", "Видео и стриминг", SiteBypassMode.Zapret, "Видеохостинг, обход через Zapret"),
            E("crunchyroll.com", "Crunchyroll", "Видео и стриминг", SiteBypassMode.Zapret, "Аниме-стриминг (часть каталога зависит от региона)"),
            E("shikimori.one", "Shikimori", "Видео и стриминг", SiteBypassMode.Zapret, "Каталог аниме, часто режется провайдерами по SNI"),
            E("myanimelist.net", "MyAnimeList", "Видео и стриминг", SiteBypassMode.Zapret, "Аниме-база и форум"),
            E("animego.org", "AnimeGO", "Видео и стриминг", SiteBypassMode.Zapret, "Блокировка ТСПУ/РКН по домену"),
            E("hdrezka.ag", "HDRezka", "Видео и стриминг", SiteBypassMode.Zapret, "Блокировка по SNI/HTTP, работает через Zapret"),
            E("netflix.com", "Netflix", "Видео и стриминг", SiteBypassMode.VpnOrProxy, "Сам сервис блокирует вход с российских IP — нужен VPN/Прокси", "nflxvideo.net"),
            E("primevideo.com", "Amazon Prime Video", "Видео и стриминг", SiteBypassMode.VpnOrProxy, "Геоблок по IP со стороны сервиса — нужен VPN/Прокси"),
            E("disneyplus.com", "Disney+", "Видео и стриминг", SiteBypassMode.VpnOrProxy, "Не работает с РФ IP — нужен VPN/Прокси"),
            E("hulu.com", "Hulu", "Видео и стриминг", SiteBypassMode.VpnOrProxy, "Доступен только с US IP — нужен VPN/Прокси"),
            E("max.com", "Max (HBO)", "Видео и стриминг", SiteBypassMode.VpnOrProxy, "Геоблок по IP — нужен VPN/Прокси"),

            // Соцсети и мессенджеры
            E("discord.com", "Discord", "Соцсети и общение", SiteBypassMode.Zapret, "Чат, обновления и голос UDP полностью работают через Zapret", "discord.gg", "discordapp.com", "discord.media", "discordapp.net"),
            E("x.com", "X (Twitter)", "Соцсети и общение", SiteBypassMode.Zapret, "Режется по SNI; лента и медиа работают через Zapret", "twitter.com", "t.co", "twimg.com"),
            E("reddit.com", "Reddit", "Соцсети и общение", SiteBypassMode.Zapret, "Иногда режется медиа/CDN, стабильно через Zapret", "redd.it", "redditmedia.com", "redditstatic.com"),
            E("signal.org", "Signal", "Соцсети и общение", SiteBypassMode.Zapret, "Блокируется по SNI, обход через Zapret"),
            E("viber.com", "Viber", "Соцсети и общение", SiteBypassMode.Zapret, "Частичная блокировка SNI/IP у некоторых провайдеров"),
            E("matrix.org", "Matrix / Element", "Соцсети и общение", SiteBypassMode.Zapret, "Федеративный мессенджер"),
            E("instagram.com", "Instagram", "Соцсети и общение", SiteBypassMode.VpnOrProxy, "Частая блокировка по IP-пулам Meta — надёжнее через VPN/Прокси", "cdninstagram.com"),
            E("facebook.com", "Facebook", "Соцсети и общение", SiteBypassMode.VpnOrProxy, "Блокируется по IP и DNS — нужен VPN/Прокси", "fbcdn.net"),
            E("threads.net", "Threads", "Соцсети и общение", SiteBypassMode.VpnOrProxy, "Инфраструктура Meta (IP-блок) — нужен VPN/Прокси"),
            E("tiktok.com", "TikTok", "Соцсети и общение", SiteBypassMode.VpnOrProxy, "Ограничения ленты для РФ со стороны сервиса — нужен VPN/Прокси"),
            E("linkedin.com", "LinkedIn", "Соцсети и общение", SiteBypassMode.VpnOrProxy, "Блокировка по IP — стабильно через VPN/Прокси"),
            E("snapchat.com", "Snapchat", "Соцсети и общение", SiteBypassMode.VpnOrProxy, "Ограничения на РФ-трафик — нужен VPN/Прокси"),

            // ИИ-сервисы (почти все режут по гео-IP)
            E("chatgpt.com", "ChatGPT", "ИИ-сервисы", SiteBypassMode.VpnOrProxy, "OpenAI блокирует РФ IP на уровне сервиса — нужен VPN/Прокси", "openai.com", "oaistatic.com", "oaiusercontent.com"),
            E("claude.ai", "Claude AI", "ИИ-сервисы", SiteBypassMode.VpnOrProxy, "Anthropic блокирует РФ IP — нужен VPN/Прокси", "anthropic.com"),
            E("gemini.google.com", "Google Gemini", "ИИ-сервисы", SiteBypassMode.VpnOrProxy, "Региональное ограничение Google для РФ IP — нужен VPN/Прокси", "aistudio.google.com"),
            E("copilot.microsoft.com", "Microsoft Copilot", "ИИ-сервисы", SiteBypassMode.VpnOrProxy, "Гео-ограничение Microsoft для РФ IP — нужен VPN/Прокси"),
            E("perplexity.ai", "Perplexity AI", "ИИ-сервисы", SiteBypassMode.VpnOrProxy, "Часто блокирует РФ IP / Cloudflare Turnstile — нужен VPN/Прокси"),
            E("midjourney.com", "Midjourney", "ИИ-сервисы", SiteBypassMode.VpnOrProxy, "Веб-интерфейс ограничивает РФ IP — нужен VPN/Прокси"),
            E("grok.com", "Grok (xAI)", "ИИ-сервисы", SiteBypassMode.VpnOrProxy, "Региональное ограничение xAI — нужен VPN/Прокси", "x.ai"),
            E("elevenlabs.io", "ElevenLabs", "ИИ-сервисы", SiteBypassMode.VpnOrProxy, "Геоблок по IP со стороны сервиса — нужен VPN/Прокси"),
            E("suno.com", "Suno AI", "ИИ-сервисы", SiteBypassMode.VpnOrProxy, "Ограничение для РФ IP — нужен VPN/Прокси"),
            E("character.ai", "Character.AI", "ИИ-сервисы", SiteBypassMode.Zapret, "Обычно открывается через Zapret (Cloudflare)"),
            E("huggingface.co", "Hugging Face", "ИИ-сервисы", SiteBypassMode.Zapret, "Модели и датасеты работают через Zapret"),
            E("civitai.com", "Civitai", "ИИ-сервисы", SiteBypassMode.Zapret, "Блокируется по SNI, открывается через Zapret"),
            E("kaggle.com", "Kaggle", "ИИ-сервисы", SiteBypassMode.Zapret, "Работает через Zapret"),

            // Музыка, графика и медиа
            E("soundcloud.com", "SoundCloud", "Музыка и медиа", SiteBypassMode.Zapret, "ТСПУ режет SNI; полностью работает через Zapret", "sndcdn.com"),
            E("bandcamp.com", "Bandcamp", "Музыка и медиа", SiteBypassMode.Zapret, "Независимая музыка — открывается через Zapret"),
            E("last.fm", "Last.fm", "Музыка и медиа", SiteBypassMode.Zapret, "Музыкальная статистика — работает через Zapret"),
            E("genius.com", "Genius", "Музыка и медиа", SiteBypassMode.Zapret, "Тексты песен (Cloudflare), работает через Zapret"),
            E("pixiv.net", "Pixiv", "Музыка и медиа", SiteBypassMode.Zapret, "Арт-платформа, открывается через Zapret", "pximg.net"),
            E("deviantart.com", "DeviantArt", "Музыка и медиа", SiteBypassMode.Zapret, "Арт-сообщество, работает через Zapret"),
            E("artstation.com", "ArtStation", "Музыка и медиа", SiteBypassMode.Zapret, "Портфолио художников, работает через Zapret"),
            E("pinterest.com", "Pinterest", "Музыка и медиа", SiteBypassMode.Zapret, "Картинки и идеи, работает через Zapret", "pinimg.com"),
            E("imgur.com", "Imgur", "Музыка и медиа", SiteBypassMode.Zapret, "Хостинг изображений, работает через Zapret"),
            E("flickr.com", "Flickr", "Музыка и медиа", SiteBypassMode.Zapret, "Фотохостинг, открывается через Zapret"),
            E("spotify.com", "Spotify", "Музыка и медиа", SiteBypassMode.VpnOrProxy, "Аккаунты/поток ограничены по региону РФ — нужен VPN/Прокси", "scdn.co"),
            E("deezer.com", "Deezer", "Музыка и медиа", SiteBypassMode.VpnOrProxy, "Недоступен в РФ по геоблоку — нужен VPN/Прокси"),
            E("tidal.com", "Tidal", "Музыка и медиа", SiteBypassMode.VpnOrProxy, "Геоблок по IP — нужен VPN/Прокси"),

            // Игры, моды и лаунчеры
            E("steamcommunity.com", "Steam Community", "Игры и моды", SiteBypassMode.Zapret, "Сообщество/профили/обсуждения работают через Zapret", "store.steampowered.com", "steamstatic.com"),
            E("nexusmods.com", "Nexus Mods", "Игры и моды", SiteBypassMode.Zapret, "Моды для игр (Cloudflare), работает через Zapret"),
            E("curseforge.com", "CurseForge", "Игры и моды", SiteBypassMode.Zapret, "Моды Minecraft/WoW, работает через Zapret"),
            E("modrinth.com", "Modrinth", "Игры и моды", SiteBypassMode.Zapret, "Моды Minecraft, работает через Zapret"),
            E("roblox.com", "Roblox", "Игры и моды", SiteBypassMode.Zapret, "Иногда режется по SNI/UDP, работает через Zapret", "rbxcdn.com"),
            E("faceit.com", "FACEIT", "Игры и моды", SiteBypassMode.Zapret, "Платформа CS2 (античит запускайте отдельно от WinDivert)"),
            E("itch.io", "itch.io", "Игры и моды", SiteBypassMode.Zapret, "Инди-игры, работает через Zapret"),
            E("gog.com", "GOG", "Игры и моды", SiteBypassMode.Zapret, "Магазин игр, сайт работает через Zapret"),
            E("chess.com", "Chess.com", "Игры и моды", SiteBypassMode.Zapret, "Заблокирован по SNI, работает через Zapret"),
            E("lichess.org", "Lichess", "Игры и моды", SiteBypassMode.Zapret, "Шахматный портал, работает через Zapret"),
            E("osu.ppy.sh", "osu!", "Игры и моды", SiteBypassMode.Zapret, "Ритм-игра и карты, работает через Zapret"),
            E("supercell.com", "Supercell (Brawl Stars/CoC)", "Игры и моды", SiteBypassMode.VpnOrProxy, "Блокирует вход из РФ на стороне серверов — нужен VPN/DNS/Прокси", "brawlstars.com"),
            E("geforcenow.com", "GeForce NOW", "Игры и моды", SiteBypassMode.VpnOrProxy, "Облачный гейминг ограничен по региону — нужен VPN/Прокси"),

            // Разработка, IT, знания и форумы
            E("github.com", "GitHub", "Разработка и IT", SiteBypassMode.Zapret, "Код и релизы, работает через Zapret (иногда ускоряет загрузку)", "githubusercontent.com", "githubassets.com"),
            E("gitlab.com", "GitLab", "Разработка и IT", SiteBypassMode.Zapret, "Репозитории и CI/CD, работает через Zapret"),
            E("bitbucket.org", "Bitbucket", "Разработка и IT", SiteBypassMode.Zapret, "Репозитории Atlassian, работает через Zapret"),
            E("stackoverflow.com", "Stack Overflow", "Разработка и IT", SiteBypassMode.Zapret, "Вопросы и ответы разработчиков, работает через Zapret", "stackexchange.com"),
            E("medium.com", "Medium", "Разработка и IT", SiteBypassMode.Zapret, "Статьи и блоги, открывается через Zapret"),
            E("substack.com", "Substack", "Разработка и IT", SiteBypassMode.Zapret, "Рассылки и блоги, работает через Zapret"),
            E("4pda.to", "4PDA", "Разработка и IT", SiteBypassMode.Zapret, "Мобильный форум, работает через Zapret"),
            E("rutracker.org", "RuTracker", "Разработка и IT", SiteBypassMode.Zapret, "Блокируется по SNI, открывается через Zapret"),
            E("nnmclub.to", "NNM-Club", "Разработка и IT", SiteBypassMode.Zapret, "Форум, открывается через Zapret", "nnm-club.me"),
            E("flibusta.is", "Flibusta", "Разработка и IT", SiteBypassMode.Zapret, "Библиотека, открывается через Zapret"),
            E("archive.org", "Internet Archive", "Разработка и IT", SiteBypassMode.Zapret, "Архив интернета, работает через Zapret"),
            E("wikipedia.org", "Wikipedia", "Разработка и IT", SiteBypassMode.Zapret, "Энциклопедия, работает через Zapret"),
            E("patreon.com", "Patreon", "Разработка и IT", SiteBypassMode.Zapret, "Платформа подписок, открывается через Zapret"),
            E("proton.me", "Proton Mail / Drive", "Разработка и IT", SiteBypassMode.Zapret, "Почта/облако часто режется ТСПУ, работает через Zapret", "protonmail.com"),
            E("mega.nz", "MEGA", "Разработка и IT", SiteBypassMode.Zapret, "Облачное хранилище, работает через Zapret"),
            E("nvidia.com", "NVIDIA (сайт/драйверы)", "Разработка и IT", SiteBypassMode.VpnOrProxy, "Скачивание драйверов/портал часто ограничены для РФ IP — нужен VPN/Прокси"),
            E("intel.com", "Intel", "Разработка и IT", SiteBypassMode.VpnOrProxy, "Загрузка драйверов/SDK блокируется для РФ IP — нужен VPN/Прокси"),
            E("amd.com", "AMD", "Разработка и IT", SiteBypassMode.VpnOrProxy, "Часть разделов и загрузок ограничена по IP — нужен VPN/Прокси"),
            E("adobe.com", "Adobe", "Разработка и IT", SiteBypassMode.VpnOrProxy, "Creative Cloud / сайт закрыт для РФ региона — нужен VPN/Прокси"),
            E("canva.com", "Canva", "Разработка и IT", SiteBypassMode.VpnOrProxy, "Сервис закрыт для РФ IP — нужен VPN/Прокси"),
            E("notion.so", "Notion", "Разработка и IT", SiteBypassMode.VpnOrProxy, "Ограничения для РФ аккаунтов/IP — нужен VPN/Прокси"),
            E("figma.com", "Figma", "Разработка и IT", SiteBypassMode.Zapret, "Редактор обычно работает через Zapret (для корп. команд — VPN)"),
            E("jetbrains.com", "JetBrains", "Разработка и IT", SiteBypassMode.VpnOrProxy, "Загрузка/лицензии ограничены для РФ IP — нужен VPN/Прокси"),
            E("hub.docker.com", "Docker Hub", "Разработка и IT", SiteBypassMode.VpnOrProxy, "Официальный реестр закрыл доступ для РФ IP — нужен VPN/Прокси или зеркало"),

            // РФ сервисы — Исключения (Direct)
            E("gosuslugi.ru", "Госуслуги", "РФ сервисы (Исключения)", SiteBypassMode.Direct, "Российский сервис — не должен проходить через Zapret/VPN"),
            E("sberbank.ru", "Сбербанк", "РФ сервисы (Исключения)", SiteBypassMode.Direct, "Банк РФ — работает напрямую", "sber.ru"),
            E("tbank.ru", "Т-Банк", "РФ сервисы (Исключения)", SiteBypassMode.Direct, "Банк РФ — работает напрямую", "tbank-online.com"),
            E("vtb.ru", "ВТБ", "РФ сервисы (Исключения)", SiteBypassMode.Direct, "Банк РФ — работает напрямую"),
            E("alfabank.ru", "Альфа-Банк", "РФ сервисы (Исключения)", SiteBypassMode.Direct, "Банк РФ — работает напрямую"),
            E("ozon.ru", "Ozon", "РФ сервисы (Исключения)", SiteBypassMode.Direct, "Маркетплейс РФ — работает напрямую"),
            E("wildberries.ru", "Wildberries", "РФ сервисы (Исключения)", SiteBypassMode.Direct, "Маркетплейс РФ — работает напрямую", "wb.ru"),
            E("yandex.ru", "Яндекс", "РФ сервисы (Исключения)", SiteBypassMode.Direct, "Сервисы РФ — работают напрямую", "ya.ru"),
            E("vk.com", "ВКонтакте", "РФ сервисы (Исключения)", SiteBypassMode.Direct, "Соцсеть РФ — работает напрямую", "vk.ru", "vkvideo.ru"),
            E("ok.ru", "Одноклассники", "РФ сервисы (Исключения)", SiteBypassMode.Direct, "Соцсеть РФ — работает напрямую"),
            E("avito.ru", "Авито", "РФ сервисы (Исключения)", SiteBypassMode.Direct, "Сервис РФ — работает напрямую"),
            E("kinopoisk.ru", "Кинопоиск", "РФ сервисы (Исключения)", SiteBypassMode.Direct, "Стриминг РФ — работает напрямую"),
            E("dns-shop.ru", "DNS", "РФ сервисы (Исключения)", SiteBypassMode.Direct, "Магазин РФ — работает напрямую")
        };

        private static SiteCatalogEntry E(string domain, string name, string category, SiteBypassMode mode, string note, params string[] extra)
        {
            return new SiteCatalogEntry
            {
                Domain = domain,
                Name = name,
                Category = category,
                Mode = mode,
                Note = note,
                ExtraDomains = extra ?? new string[0]
            };
        }

        public static SiteCatalogEntry[] GetCatalog()
        {
            var copy = new SiteCatalogEntry[CatalogEntries.Length];
            for (int i = 0; i < CatalogEntries.Length; i++)
            {
                SiteCatalogEntry src = CatalogEntries[i];
                copy[i] = new SiteCatalogEntry
                {
                    Domain = src.Domain,
                    Name = src.Name,
                    Category = src.Category,
                    Mode = src.Mode,
                    Note = src.Note,
                    ExtraDomains = src.ExtraDomains != null ? (string[])src.ExtraDomains.Clone() : new string[0]
                };
            }
            return copy;
        }

        public static string NormalizeDomain(string input)
        {
            if (string.IsNullOrWhiteSpace(input))
                return null;
            string s = input.Trim();
            foreach (char c in s)
            {
                if (char.IsControl(c) || char.IsWhiteSpace(c))
                    return null;
            }
            if (s.IndexOf('@') >= 0)
                return null;

            string host = s;
            if (s.IndexOf("://", StringComparison.Ordinal) >= 0)
            {
                Uri uri;
                if (!Uri.TryCreate(s, UriKind.Absolute, out uri))
                    return null;
                if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                    return null;
                if (!string.IsNullOrEmpty(uri.UserInfo))
                    return null;
                host = uri.Host;
            }
            else
            {
                if (host.IndexOf('?') >= 0 || host.IndexOf('#') >= 0)
                    return null;
                int slash = host.IndexOf('/');
                if (slash >= 0) host = host.Substring(0, slash);
                int colon = host.IndexOf(':');
                if (colon >= 0)
                {
                    int parsedPort;
                    if (!int.TryParse(host.Substring(colon + 1), out parsedPort) || parsedPort <= 0 || parsedPort > 65535)
                        return null;
                    host = host.Substring(0, colon);
                }
            }

            host = host.Trim().TrimStart('^').Trim('.').ToLowerInvariant();
            if (host.StartsWith("www.", StringComparison.Ordinal))
                host = host.Substring(4);
            if (host.Length < 3 || host.Length > 253 || !host.Contains("."))
                return null;
            if (Uri.CheckHostName(host) != UriHostNameType.Dns)
                return null;

            string[] labels = host.Split('.');
            if (labels.Length < 2)
                return null;
            foreach (string label in labels)
            {
                if (label.Length == 0 || label.Length > 63)
                    return null;
                if (label[0] == '-' || label[label.Length - 1] == '-')
                    return null;
                foreach (char ch in label)
                {
                    bool ok = (ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9') || ch == '-';
                    if (!ok)
                        return null;
                }
            }
            string tld = labels[labels.Length - 1];
            if (tld.Length < 2)
                return null;
            return host;
        }

        public static List<string> GetUserIncludeDomains()
        {
            return ReadDomainList(UserIncludePath);
        }

        public static List<string> GetUserExcludeDomains()
        {
            return ReadDomainList(UserExcludePath);
        }

        public static HashSet<string> GetAllActiveZapretDomains()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in new[] { BuiltInGeneralPath, BuiltInGooglePath, UserIncludePath })
            {
                foreach (string d in ReadDomainList(path))
                    set.Add(d.TrimStart('^'));
            }
            return set;
        }

        public static HashSet<string> GetAllActiveExcludeDomains()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in new[] { BuiltInExcludePath, UserExcludePath })
            {
                foreach (string d in ReadDomainList(path))
                    set.Add(d.TrimStart('^'));
            }
            return set;
        }

        public static bool AddUserDomain(string rawDomain, bool isExclude)
        {
            string norm = NormalizeDomain(rawDomain);
            if (norm == null) return false;
            return AddUserDomains(new[] { norm }, isExclude) > 0;
        }

        private static readonly object ListFileLock = new object();

        public static int AddUserDomains(IEnumerable<string> rawDomains, bool isExclude)
        {
            if (rawDomains == null) return 0;
            lock (EmbeddedZapretEngine.StartLock)
            {
                EmbeddedZapretEngine.EnsureExtracted();
                lock (ListFileLock)
                {
                if (!Directory.Exists(ListsDir))
                    Directory.CreateDirectory(ListsDir);

                string targetPath = isExclude ? UserExcludePath : UserIncludePath;
                string oppositePath = isExclude ? UserIncludePath : UserExcludePath;

                List<string> targetList;
                List<string> oppositeList;
                if (!TryReadDomainList(targetPath, out targetList) || !TryReadDomainList(oppositePath, out oppositeList))
                    return 0;

                var originalTarget = new List<string>(targetList);
                var targetSet = new HashSet<string>(targetList.Select(x => x.TrimStart('^')), StringComparer.OrdinalIgnoreCase);
                int added = 0;
                int removedOpposite = 0;

                foreach (string raw in rawDomains)
                {
                    string norm = NormalizeDomain(raw);
                    if (norm == null) continue;
                    removedOpposite += oppositeList.RemoveAll(x => string.Equals(x.TrimStart('^'), norm, StringComparison.OrdinalIgnoreCase));
                    if (targetSet.Add(norm))
                    {
                        targetList.Add(norm);
                        added++;
                    }
                }

                if (added == 0 && removedOpposite == 0)
                    return 0;

                if (added > 0 && !WriteDomainList(targetPath, targetList))
                    return 0;

                if (removedOpposite > 0 && !WriteDomainList(oppositePath, oppositeList))
                {
                    if (added > 0 && !WriteDomainList(targetPath, originalTarget))
                        LoggerService.Warn("Не удалось откатить список доменов после ошибки переноса: " + Path.GetFileName(targetPath));
                    return 0;
                }
                return added > 0 ? added : removedOpposite;
                }
            }
        }

        public static bool RemoveUserDomain(string domain, bool isExclude)
        {
            string norm = NormalizeDomain(domain);
            if (norm == null) return false;
            lock (EmbeddedZapretEngine.StartLock)
            {
                lock (ListFileLock)
                {
                    string targetPath = isExclude ? UserExcludePath : UserIncludePath;
                    List<string> list;
                    if (!TryReadDomainList(targetPath, out list))
                        return false;
                    int removed = list.RemoveAll(x => string.Equals(x.TrimStart('^'), norm, StringComparison.OrdinalIgnoreCase));
                    if (removed > 0)
                        return WriteDomainList(targetPath, list);
                    return false;
                }
            }
        }

        public static int AddAllZapretCatalogDomains()
        {
            var existing = GetAllActiveZapretDomains();
            var toAdd = new List<string>();
            foreach (SiteCatalogEntry entry in CatalogEntries)
            {
                if (entry.Mode != SiteBypassMode.Zapret)
                    continue;
                if (!existing.Contains(entry.Domain))
                    toAdd.Add(entry.Domain);
                if (entry.ExtraDomains != null)
                {
                    foreach (string ex in entry.ExtraDomains)
                    {
                        if (!existing.Contains(ex))
                            toAdd.Add(ex);
                    }
                }
            }
            return AddUserDomains(toAdd, false);
        }

        private static List<string> ReadDomainList(string path)
        {
            List<string> list;
            TryReadDomainList(path, out list);
            return list;
        }

        private static bool TryReadDomainList(string path, out List<string> list)
        {
            list = new List<string>();
            if (!File.Exists(path))
                return true;
            try
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
                {
                    string t = (line ?? "").Trim();
                    if (string.IsNullOrEmpty(t) || t.StartsWith("#"))
                        continue;
                    if (seen.Add(t))
                        list.Add(t);
                }
                return true;
            }
            catch (Exception ex)
            {
                LoggerService.Warn("Не удалось прочитать список доменов (" + Path.GetFileName(path) + "): " + ex.Message);
                return false;
            }
        }

        private static bool WriteDomainList(string path, List<string> domains)
        {
            string tmpPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);
                string content = domains.Count > 0
                    ? string.Join(Environment.NewLine, domains) + Environment.NewLine
                    : "";
                File.WriteAllText(tmpPath, content, new UTF8Encoding(false));
                if (File.Exists(path))
                    File.Replace(tmpPath, path, null);
                else
                    File.Move(tmpPath, path);
                return true;
            }
            catch (Exception ex)
            {
                LoggerService.Warn("Не удалось сохранить список доменов (" + Path.GetFileName(path) + "): " + ex.Message);
                return false;
            }
            finally
            {
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            }
        }
    }
}
