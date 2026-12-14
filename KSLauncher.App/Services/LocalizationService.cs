using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace KSLauncher.App.Services;

public static class LocalizationService
{
    private static readonly ConditionalWeakTable<DependencyObject, string> BaseRuContent = new();
    private static readonly ConditionalWeakTable<DependencyObject, string> BaseRuTooltip = new();

    private static readonly HashSet<string> DynamicNamedControls = new(StringComparer.Ordinal)
    {
        "PlayButton",
        "NavFriendsButton",
        "FriendsTabBtn",
        "IncomingTabBtn",
        "OutgoingTabBtn",
        "FriendsCountText",
        "MyFriendSystemText",
        "PageTitle",
        "StatusText",
        "ProgressText",
        "ProfileSummaryText",
        "ProfileSummarySubtext",
        "RamLabel",
        "RamWarningText",
        "HardwareLabel",
        "ServerStatusText",
        "ServerDescText",
        "ServerSubtext",
        "LibraryRunningTitleText",
        "ModTargetInfoText",
        "CloudStatusText",
        "ElyStatusText",
        "UpdateStatusText",
        "JavaStatusText",
        "GameDirectoryStatusText",
        "BackgroundStatusText",
        "FxDensityLabel",
        "FxSpeedLabel",
        "ActiveAccentColorLabel",
        "AccentModeLabel",
        "AccentApplyStatus",
        "LanguageApplyStatus",
        "PublicIpText",
        "LocalLanIpText",
        "SelectedServerTitle",
        "SelectedServerStatus",
        "SidebarProfileSubtext"
    };

    private static readonly Dictionary<string, string> RuToEn = new(StringComparer.Ordinal)
    {
        // Сайдбар и заголовок
        ["РАЗДЕЛЫ"] = "SECTIONS",
        ["⌂    Главная"] = "⌂    Home",
        ["▦    Библиотека"] = "▦    Library",
        ["⌘    Моды и ресурсы"] = "⌘    Mods & Resources",
        ["◉    Аккаунты"] = "◉    Accounts",
        ["⚙    Настройки"] = "⚙    Settings",
        ["👥    Друзья"] = "👥    Friends",
        ["🖥    Серверы"] = "🖥    Servers",
        ["БЫСТРЫЙ ДОСТУП"] = "QUICK ACCESS",
        ["2× ОТКРЫТЬ"] = "DOUBLE-CLICK TO OPEN",
        ["Главная"] = "Home",
        ["Библиотека"] = "Library",
        ["Моды"] = "Mods",
        ["Настройки"] = "Settings",
        ["Друзья"] = "Friends",
        ["Серверы"] = "Servers",
        ["Главная · дважды нажми, чтобы открыть"] = "Home · double-click to open",
        ["Библиотека · дважды нажми, чтобы открыть"] = "Library · double-click to open",
        ["Моды · дважды нажми, чтобы открыть"] = "Mods · double-click to open",
        ["Аккаунты · дважды нажми, чтобы открыть"] = "Accounts · double-click to open",
        ["Настройки · дважды нажми, чтобы открыть"] = "Settings · double-click to open",
        ["Друзья · дважды нажми, чтобы открыть"] = "Friends · double-click to open",
        ["Серверы · дважды нажми, чтобы открыть"] = "Servers · double-click to open",
        ["АКТИВНЫЙ ПРОФИЛЬ"] = "ACTIVE PROFILE",
        ["⚙ Настроить"] = "⚙ Manage",
        ["Управление аккаунтами и вход"] = "Account management & sign in",
        ["Локальная сессия"] = "Local session",
        ["Обзор"] = "Overview",
        ["  ◈  Карта миров (перейти обратно)"] = "  ◈  World map (go back)",
        ["Вернуться к выбору раздела"] = "Return to section map",
        ["KS WORLDS  /  ТВОЙ МАРШРУТ"] = "KS WORLDS  /  YOUR ROUTE",
        ["Куда отправимся?"] = "Where to next?",
        ["ШЕСТЬ ЗОН · ОДИН СТАРТ"] = "SIX ZONES · ONE START",
        ["Твои сборки и игровые профили"] = "Your modpacks and game profiles",
        ["Открытия"] = "Discover",
        ["Моды и ресурспаки для нового опыта"] = "Mods and resource packs for a new experience",
        ["Профили"] = "Profiles",
        ["Выбери, кем войти в свой мир"] = "Choose who enters your world",
        ["Команда"] = "Party",
        ["Друзья и совместные приключения"] = "Friends and shared adventures",
        ["Подключайся или создай свой"] = "Join or create your own",
        ["Настройка мира"] = "World settings",
        ["Оформи лаунчер под себя"] = "Make the launcher yours",
        ["Свернуть"] = "Minimize",
        ["Развернуть или восстановить"] = "Maximize or restore",
        ["Закрыть"] = "Close",

        // Главная
        ["▶   УСТАНОВИТЬ И ИГРАТЬ"] = "▶   INSTALL AND PLAY",
        ["▶   ИГРАТЬ"] = "▶   PLAY",
        ["⏹   ОСТАНОВИТЬ СБОРКУ"] = "⏹   STOP INSTANCE",
        ["Принудительно закрыть зависшее окно игры или фоновый процесс Minecraft"] = "Force close frozen game window or background Minecraft process",
        ["СБОРКА / РЕЖИМ"] = "BUILD / MODE",
        ["ВЕРСИЯ"] = "VERSION",
        ["ЯДРО"] = "LOADER",
        ["📚  Библиотека ➔"] = "📚  Library ➔",
        ["Открыть библиотеку для настройки модов, ядер и создания новых сборок"] = "Open Library to configure mods, loaders and create new modpacks",
        ["БЫСТРЫЕ НАСТРОЙКИ"] = "QUICK SETTINGS",
        ["ВЕРСИЯ И СБОРКА"] = "VERSION & BUILD",
        ["Обычная версия · Vanilla"] = "Standard version · Vanilla",
        ["Чистый запуск · каталог релизов Mojang"] = "Clean launch · Mojang releases catalog",
        ["ПАМЯТЬ JVM"] = "JVM MEMORY",
        ["Оставьте запас памяти для Windows"] = "Leave memory headroom for Windows",
        ["СИСТЕМА"] = "SYSTEM",
        ["Определение…"] = "Detecting…",
        ["JVM сама распределяет CPU-потоки"] = "JVM distributes CPU threads automatically",
        ["СОСТОЯНИЕ ЗАПУСКА"] = "LAUNCH STATUS",
        ["📋   Консоль логов"] = "📋   Log Console",
        ["🔧   Починить сборку"] = "🔧   Repair Pack",
        ["ГОТОВ"] = "READY",
        ["Загружаю полный список официальных версий Minecraft…"] = "Loading official Minecraft versions list…",
        ["СЕРВЕРЫ СООБЩЕСТВА"] = "COMMUNITY SERVERS",
        ["🌐 СЕРВЕРЫ KS NETWORK"] = "🌐 KS NETWORK SERVERS",
        ["Пока что никто не играет (0 / 500 онлайн)"] = "Nobody is playing yet (0 / 500 online)",
        ["KS Network · Официальные сервера"] = "KS Network · Official Servers",
        ["Серверы готовятся к открытию нового сезона. Скоро здесь появится мониторинг популярных режимов с автоподключением. А пока вы можете играть в одиночном режиме или со своими сборками модов!"] = "Servers are preparing for the new season. Live mode monitoring with auto-connect is coming soon. Meanwhile you can play singleplayer or with your own modpacks!",
        ["📋 Скопировать IP"] = "📋 Copy IP",
        ["Скопировать адрес сервера для игры"] = "Copy server address to clipboard",
        ["⚡ Скоро открытие"] = "⚡ Opening soon",
        ["НОВОВВЕДЕНИЯ И ОБНОВЛЕНИЯ"] = "WHATS NEW & UPDATES",
        ["Что нового"] = "Changelog",
        ["▦ Библиотека и кастомные версии"] = "▦ Library & Custom Builds",
        ["Создавайте собственные версии и сборки в Библиотеке с выбором любого названия, загрузчика и добавлением модов с автоскачиванием зависимостей."] = "Create custom versions and modpacks in Library with any name, loader, and automatic mod dependency downloads.",
        ["🛡️ Защита от угроз и умная починка (v0.3.4)"] = "🛡️ Threat Protection & Smart Repair",
        ["Проверка SHA-256/SHA-512 всех загрузок, защита .mrpack от path-traversal, статический скан JAR-модов на дропперы/стилеры и сканирование через Windows Defender."] = "SHA-256/SHA-512 verification, .mrpack path-traversal guard, static JAR scan for droppers/stealers, and Windows Defender check.",
        ["⚡ Поиск модов по Enter"] = "⚡ Instant Mod Search on Enter",
        ["Больше не нужно кликать мышью: наберите название мода и просто нажмите клавишу Enter для мгновенного поиска."] = "Just type a mod name and press Enter for instant search.",
        ["📦 Поддержка CurseForge и Modrinth"] = "📦 CurseForge & Modrinth Support",
        ["Выбирайте между двумя крупнейшими каталогами модов в один клик. Все обязательные зависимости скачиваются автоматически!"] = "Switch between the two largest mod catalogs in one click. Required dependencies download automatically!",
        ["🌐 Выбор языка при скачивании"] = "🌐 Language Selection",
        ["Выберите русский или английский язык прямо при скачивании лаунчера и установке игры."] = "Choose Russian or English for the launcher interface and Minecraft.",
        ["🎨 Параллельный умный видео-фон"] = "🎨 Parallel Smart Video Background",
        ["Фоновые обои и видео работают параллельно, а цвета палитры лаунчера автоматически адаптируются под ваш фон."] = "Image wallpaper and video backgrounds run smoothly while accent colors adapt automatically.",

        // Библиотека
        ["Библиотека версий и сборок"] = "Versions & Modpacks Library",
        ["Управление игровыми профилями, создание новых сборок с автоматической установкой модов и их зависимостей."] = "Manage game profiles and create new modpacks with automatic dependency installation.",
        ["Создать новую версию или сборку"] = "Create new version or modpack",
        ["Задайте название сборки, выберите версию Minecraft, загрузчик и отметьте нужные моды — все обязательные зависимости скачаются автоматически!"] = "Enter a build name, select Minecraft version, loader and desired mods — required dependencies download automatically!",
        ["Название сборки"] = "Build name",
        ["Версия Minecraft"] = "Minecraft version",
        ["Загрузчик"] = "Loader",
        ["➕   Создать сборку"] = "➕   Create Build",
        ["🧩 Добавить моды в сборку (скачиваются вместе со всеми зависимостями):"] = "🧩 Add mods to build (downloaded with all dependencies):",
        ["Зависимости загружаются автоматически"] = "Dependencies download automatically",
        ["Sodium / Оптимизация FPS"] = "Sodium / FPS Boost",
        ["FerriteCore (память)"] = "FerriteCore (Memory)",
        ["JEI (Рецепты крафтов)"] = "JEI (Crafting Recipes)",
        ["УСТАНОВЛЕННЫЕ СБОРКИ"] = "INSTALLED BUILDS",
        ["🔄  Обновить список"] = "🔄  Refresh List",
        ["⏹   Остановить сборку"] = "⏹   Stop Instance",
        ["Сборка сейчас запущена"] = "Instance is currently running",
        ["Если игра зависла, окно не отвечает или остался фоновый процесс — нажмите кнопку остановки:"] = "If the game froze or left a background process, click Stop:",
        ["⚠️ Сбой"] = "⚠️ Crash",
        ["🧩 Модов в сборке: "] = "🧩 Mods in build: ",
        ["▶   Играть"] = "▶   Play",
        ["⌘   Моды"] = "⌘   Mods",
        ["🔄   Обновить все моды"] = "🔄   Update All Mods",
        ["🛡   Проверить файлы"] = "🛡   Check Files",
        ["Проверить целостность файлов, библиотек (OpenAL и др.) и скачать недостающие"] = "Verify integrity of files, libraries (OpenAL, etc.) and download missing ones",
        ["🔧   Починить сборку"] = "🔧   Repair Build",
        ["📁   Папка"] = "📁   Folder",

        // Моды
        ["Каталог модов и ресурсов"] = "Mods & Resources Catalog",
        ["Ищите и устанавливайте проекты прямо в выбранную сборку из Библиотеки. Поддерживаются Modrinth и CurseForge с автоскачиванием зависимостей."] = "Search and install mods directly into any Library build. Supports Modrinth & CurseForge with automatic dependencies.",
        ["Устанавливать в сборку:"] = "Install into build:",
        ["Общая папка (сборка не выбрана)"] = "Shared folder (no build selected)",
        ["✕ Сбросить"] = "✕ Reset",
        ["🔍   Найти моды"] = "🔍   Search Mods",

        // Аккаунты
        ["Аккаунты"] = "Accounts",
        ["Управление профилями игры и учётной записью KS System."] = "Manage game profiles and your KS System account.",
        ["Сохранённые аккаунты"] = "Saved Accounts",
        ["Быстрое переключение профиля в один клик"] = "Switch active profile in one click",
        ["✔ АКТИВЕН"] = "✔ ACTIVE",
        ["Удалить"] = "Remove",
        ["2× клик для активации"] = "Double-click to activate",
        ["Офлайн-профиль"] = "Offline Profile",
        ["🧵 Загрузить PNG-скин для офлайн-профиля"] = "🧵 Upload PNG skin for offline profile",
        ["PNG 64×64 или 64×32 · до 4 МБ. Файл применяется к этому нику в локальной игре и при запуске скинового профиля KS/Offline."] = "PNG 64×64 or 64×32 · up to 4 MB. Applied to this name in singleplayer and when launching a KS/Offline profile.",
        ["Локальный ник. Не даёт доступ к серверам online-mode."] = "Local nickname. Does not grant access to online-mode servers.",
        ["Сохранить ник"] = "Save Nickname",
        ["Microsoft · Minecraft Java"] = "Microsoft · Minecraft Java",
        ["Официальный вход Microsoft → Xbox → Minecraft. Сессия игры хранится в памяти лаунчера."] = "Official Microsoft → Xbox → Minecraft sign-in. Game session is kept in launcher memory.",
        ["Войти через Microsoft"] = "Sign in with Microsoft",
        ["KS System · аккаунт лаунчера"] = "KS System · Launcher Account",
        ["Регистрация и косметика KS System. Этот аккаунт не заменяет лицензию Microsoft. URL сайта/API задаётся после публикации на Cloudflare."] = "Registration & cosmetics for KS System. Does not replace a Microsoft license.",
        ["Ник KS System"] = "KS System Nickname",
        ["Пароль"] = "Password",
        ["Войти"] = "Sign In",
        ["Регистрация"] = "Register",
        ["Выйти"] = "Sign Out",
        ["Не подключено"] = "Not connected",
        ["Загрузить скин"] = "Upload Skin",
        ["Загрузить плащ"] = "Upload Cape",
        ["Обновить косметику"] = "Refresh Cosmetics",
        ["Войдите в KS System, чтобы загрузить свои скины."] = "Sign in to KS System to load your skins.",
        ["Скин (64×64)"] = "Skin (64×64)",
        ["Плащ (64×32)"] = "Cape (64×32)",
        ["Ely.by"] = "Ely.by",
        ["🌐  Открыть загрузку скина Ely.by"] = "🌐  Open Ely.by skin upload",
        ["В игре Ely.by-скины видны через систему Ely.by; для других игроков на сервере также нужна поддержка этой системы."] = "Ely.by skins use Ely.by's skin system; the server or other players also need support for that system.",
        ["Вход откроется на ely.by; секрет OAuth хранится только в Cloudflare Worker. Укажите URL вашего KS Worker ниже."] = "Sign-in opens on ely.by; OAuth secret is stored safely on the Cloudflare Worker.",
        ["💾  Сохранить"] = "💾  Save",
        ["➕  Добавить аккаунт Ely.by"] = "➕  Add Ely.by Account",
        ["Укажите Worker URL и нажмите «Войти через Ely.by»"] = "Enter Worker URL and click «Add Ely.by Account»",

        // Настройки
        ["Настройки лаунчера"] = "Launcher Settings",
        ["Параметры графики, среды выполнения Java и оформления."] = "Graphics, Java runtime, appearance and language settings.",
        ["ОБНОВЛЕНИЕ ЛАУНЧЕРА"] = "LAUNCHER UPDATES",
        ["Обновляйте лаунчер в 1 клик прямо из настроек без необходимости повторно скачивать установщик."] = "Update the launcher in 1 click directly from Settings without re-downloading the installer.",
        ["⚡   Проверить и обновить лаунчер"] = "⚡   Check & Update Launcher",
        ["Среда выполнения Java (JRE / JDK)"] = "Java Runtime (JRE / JDK)",
        ["Лаунчер автоматически определяет установленные версии Java в системе (Java 8, 17, 21)."] = "Launcher automatically detects installed Java versions on your PC (Java 8, 17, 21).",
        ["Обзор..."] = "Browse...",
        ["Рекомендуется оставить автоматический выбор."] = "Automatic selection is recommended.",
        ["Папка файлов Minecraft и сборок"] = "Minecraft & Builds Directory",
        ["Все версии, моды, библиотеки и миры сохраняются в этой папке. Можно выбрать любой диск (D:, E:, F:), чтобы освободить системный диск C:."] = "All versions, mods, libraries and worlds are saved here. You can pick any drive (D:, E:, F:) to free C:.",
        ["📂  Открыть"] = "📂  Open",
        ["Используется стандартное расположение: %APPDATA%\\KSLauncher\\instances"] = "Using default location: %APPDATA%\\KSLauncher\\instances",
        ["Фон лаунчера"] = "Launcher Background",
        ["Выберите изображение или MP4-видео. Видео и фоновое изображение работают параллельно, а цвета палитры лаунчера автоматически адаптируются под ваш фон."] = "Select an image or MP4 video. Colors adapt automatically to your background.",
        ["Выбрать изображение или MP4"] = "Choose Image or MP4",
        ["Убрать фон"] = "Clear Background",
        ["✨ Подобрать цвета по фону"] = "✨ Match Colors from Background",
        ["Используется стандартный фон"] = "Using default background",
        ["Затемнение фона · регулирует затемнение обоев"] = "Background dim · adjusts wallpaper darkness",
        ["Прозрачность окон и панелей · делает фон лаунчера видимым"] = "Panel opacity · reveals launcher background",
        ["Атмосферные эффекты частиц (FX)"] = "Atmospheric Particle Effects (FX)",
        ["Анимированные эффекты на фоне лаунчера. Частицы адаптируются под ваши выбранные цвета и градиенты, красиво просвечивая сквозь полупрозрачные окна."] = "Animated background particle effects synced with your accent theme.",
        ["ТИП ЭФФЕКТА"] = "EFFECT TYPE",
        ["Без эффектов"] = "None",
        ["Дождь"] = "Rain",
        ["Снегопад"] = "Snow",
        ["Парящие искры"] = "Floating Sparks",
        ["Матричный поток"] = "Matrix Stream",
        ["КОЛИЧЕСТВО ЧАСТИЦ"] = "PARTICLE COUNT",
        ["Скорость движения частиц"] = "Particle speed",
        ["Цвет 1"] = "Color 1",
        ["Цвет 2"] = "Color 2",
        ["Настройка оттенка"] = "Accent Setup",
        ["Цвет 1 · яркость"] = "Color 1 · brightness",
        ["Матовый цвет · один оттенок"] = "Solid color · single shade",
        ["Градиент · два цвета"] = "Gradient · two colors",
        ["🎲  Случайная палитра"] = "🎲  Random palette",
        ["Применить новую яркую пару цветов"] = "Apply a new vivid color pair",
        ["Предпросмотр"] = "Preview",
        ["Применить"] = "Apply",
        ["Изменения вступят в силу после применения"] = "Changes take effect after clicking Apply",
        ["Версии Minecraft"] = "Minecraft Versions",
        ["Загружается полный список из Mojang. Снимки и beta можно включить отдельно."] = "Loads full Mojang version list. Snapshots and betas can be toggled.",
        ["Показывать snapshots и старые версии"] = "Show snapshots and older versions",
        ["Память и производительность"] = "Memory & Performance",
        ["Java автоматически использует доступные логические потоки. Увеличение числа ядер флагом не ускоряет генерацию мира и может ухудшить отзывчивость Windows."] = "Java automatically scales CPU threads. Keep defaults for smooth Windows responsiveness.",
        ["Включить String Deduplication"] = "Enable String Deduplication",
        ["Язык интерфейса и игры"] = "Interface & Game Language",
        ["Выберите язык для лаунчера и процесса скачивания/установки игры."] = "Select language for the launcher UI and Minecraft.",
        ["Нажмите «Применить» для обновления языка лаунчера"] = "Click «Apply» to update launcher language",

        // Друзья
        ["Добавляйте друзей по ID (KS-12345678) или вставляйте код приглашения KSINV:... — работает с любыми аккаунтами и из любой страны."] = "Add friends by KS-ID (KS-12345678), nickname, or paste invite code KSINV:... — works worldwide across all account types.",
        ["Мой ID: "] = "My ID: ",
        ["Система: Offline"] = "System: Offline",
        ["🔄 Обновить"] = "🔄 Refresh",
        ["Обновить статусы друзей (в сети / не в сети)"] = "Refresh friends online/offline statuses",
        ["📋 Скопировать мой ID"] = "📋 Copy my ID",
        ["ВХОДЯЩИЕ ПРИГЛАШЕНИЯ"] = "INCOMING INVITES",
        ["⬇ Принять и зайти"] = "⬇ Accept & Join",
        ["Отклонить"] = "Decline",
        ["+ Отправить запрос в друзья"] = "+ Send Friend Request",
        ["Пока нет друзей. Введите ник или KS-ID выше, чтобы отправить запрос в друзья — друг появится здесь, как только примет заявку."] = "No friends yet. Enter a nickname or KS-ID above to send a friend request — they will appear here once accepted.",
        ["▶ Зайти к другу"] = "▶ Join Friend",
        ["✉ Позвать"] = "✉ Invite",
        ["Удалить из друзей у обоих"] = "Remove mutual friend",
        ["Нет входящих запросов в друзья."] = "No incoming friend requests.",
        ["Хочет добавить вас в друзья"] = "Wants to add you as a friend",
        ["✓ Принять"] = "✓ Accept",
        ["✕ Отклонить"] = "✕ Decline",
        ["Нет отправленных запросов в друзья."] = "No outgoing friend requests.",
        ["Ожидает подтверждения от игрока..."] = "Waiting for player confirmation...",
        ["✕ Отменить запрос"] = "✕ Cancel Request",

        // Серверы
        ["Локальный хостинг серверов"] = "Local Server Hosting",
        ["Создайте сервер на своём ПК. По умолчанию он доступен только в локальной сети; внешний доступ через UPnP можно включить отдельно."] = "Host a server on your PC. It is local-network only by default; you can enable external access through UPnP separately.",
        ["Разрешить подключение из интернета (UPnP)"] = "Allow connections from the internet (UPnP)",
        ["Проверять лицензию Microsoft (online-mode)"] = "Verify Microsoft ownership (online-mode)",
        ["Offline mode позволяет выдавать себя за другое имя. Отключайте проверку только если это действительно нужно."] = "Offline mode lets players impersonate other names. Disable account verification only when you need it.",
        ["Если выключить, можно заходить с KS/Offline/Ely.by, но имена игроков на сервере не подтверждаются."] = "When disabled, KS/Offline/Ely.by profiles can join, but player names are not verified.",
        ["Microsoft auth"] = "Microsoft account verified",
        ["Offline mode · ник не подтверждается"] = "Offline mode · names are unverified",
        ["Создайте сервер на ПК (2–4+ ГБ ОЗУ). Подключение работает для любых аккаунтов (Microsoft, Ely.by, KS, Offline) и из других стран (UPnP)."] = "Host a local server (2–4+ GB RAM). Works across Microsoft, Ely.by, KS, Offline accounts worldwide (UPnP).",
        ["Название сервера"] = "Server name",
        ["Версия MC"] = "MC Version",
        ["Ядро"] = "Core",
        ["Оперативка (ОЗУ)"] = "Memory (RAM)",
        ["Порт"] = "Port",
        ["Описание (MOTD)"] = "Description (MOTD)",
        ["Слоты"] = "Max Players",
        ["Режим игры"] = "Gamemode",
        ["Сложность"] = "Difficulty",
        ["Белый список (Whitelist)"] = "Whitelist",
        ["✓ Вход открыт для всех аккаунтов (Microsoft, Ely.by, KS, Offline)"] = "✓ Open for all accounts (Microsoft, Ely.by, KS, Offline)",
        ["+ Создать сервер"] = "+ Create Server",
        ["Мои серверы"] = "My Servers",
        ["Выберите или создайте сервер"] = "Select or create a server",
        ["Статус: остановлен"] = "Status: stopped",
        ["▶ Запустить"] = "▶ Start",
        ["■ Стоп"] = "■ Stop",
        ["🎮 Зайти"] = "🎮 Join",
        ["✉ Позвать друзей"] = "✉ Invite Friends",
        ["📋 Скопировать IP"] = "📋 Copy IP",
        ["🗑 Удалить"] = "🗑 Delete",
        ["💾 Применить ОЗУ"] = "💾 Apply RAM",
        ["Отправить"] = "Send",
        ["KS LAUNCHER · WINDOWS DESKTOP"] = "KS LAUNCHER · WINDOWS DESKTOP"
    };

    public static string T(string lang, string ru, string en) => string.Equals(lang, "en", StringComparison.OrdinalIgnoreCase) ? en : ru;

    public static void Apply(Window root, string lang)
    {
        bool isEn = string.Equals(lang, "en", StringComparison.OrdinalIgnoreCase);
        var visited = new HashSet<DependencyObject>();
        ApplyLogicalRecursive(root, isEn, visited);
        ApplyVisualRecursive(root, isEn, visited);
    }

    public static void ApplyVisualOnly(DependencyObject root, string lang)
    {
        bool isEn = string.Equals(lang, "en", StringComparison.OrdinalIgnoreCase);
        var visited = new HashSet<DependencyObject>();
        ApplyVisualRecursive(root, isEn, visited);
    }

    private static void ApplyLogicalRecursive(DependencyObject node, bool isEn, HashSet<DependencyObject> visited)
    {
        if (!visited.Add(node)) return;
        TranslateNode(node, isEn);
        foreach (var child in LogicalTreeHelper.GetChildren(node))
        {
            if (child is DependencyObject dep)
                ApplyLogicalRecursive(dep, isEn, visited);
        }
        if (node is ItemsControl ic)
        {
            foreach (var item in ic.Items)
            {
                if (item is DependencyObject depItem)
                    ApplyLogicalRecursive(depItem, isEn, visited);
            }
        }
    }

    private static void ApplyVisualRecursive(DependencyObject node, bool isEn, HashSet<DependencyObject> visited)
    {
        if (node is ComboBox or TextBox or PasswordBox)
            return;

        if (visited.Add(node))
            TranslateNode(node, isEn);

        int count = VisualTreeHelper.GetChildrenCount(node);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(node, i);
            ApplyVisualRecursive(child, isEn, visited);
        }
    }

    private static void TranslateNode(DependencyObject node, bool isEn)
    {
        if (node is FrameworkElement fe)
        {
            if (fe.ToolTip is string tipStr && !string.IsNullOrEmpty(tipStr))
            {
                if (!BaseRuTooltip.TryGetValue(fe, out var ruTip))
                {
                    ruTip = tipStr;
                    BaseRuTooltip.Add(fe, ruTip);
                }
                fe.ToolTip = isEn ? TranslateText(ruTip) : ruTip;
            }

            if (!string.IsNullOrEmpty(fe.Name) && DynamicNamedControls.Contains(fe.Name))
                return;
        }

        if (node is TextBlock tb && !string.IsNullOrEmpty(tb.Text))
        {
            if (!BaseRuContent.TryGetValue(tb, out var ruText))
            {
                ruText = tb.Text;
                BaseRuContent.Add(tb, ruText);
            }
            tb.Text = isEn ? TranslateText(ruText) : ruText;
        }
        else if (node is ContentControl cc && cc.Content is string strContent && !string.IsNullOrEmpty(strContent))
        {
            if (!BaseRuContent.TryGetValue(cc, out var ruContent))
            {
                ruContent = strContent;
                BaseRuContent.Add(cc, ruContent);
            }
            cc.Content = isEn ? TranslateText(ruContent) : ruContent;
        }
    }

    public static string TranslateText(string ru)
    {
        if (RuToEn.TryGetValue(ru, out var exact)) return exact;

        if (ru.StartsWith("Версия v", StringComparison.Ordinal))
            return "Version v" + ru["Версия v".Length..];

        var bannerMatch = Regex.Match(ru, @"^KS Launcher (v[\d.]+) • Свежее обновление$");
        if (bannerMatch.Success)
            return $"KS Launcher {bannerMatch.Groups[1].Value} • Latest Update";

        var dlMatch = Regex.Match(ru, @"^(.+) скачиваний$");
        if (dlMatch.Success)
            return $"{dlMatch.Groups[1].Value} downloads";

        return ru;
    }
}
