using System.Globalization;
using System.Text.RegularExpressions;

namespace MacDock.Core;

/// <summary>
/// 界面语言。源文本是英文：<see cref="T(string)"/> 按当前语言在简体中文或意大利语表里查，
/// 查不到就返回英文原文（所以缺一条译文时界面上永远不会是空白）。
/// </summary>
internal static class Loc
{
    /// <summary>当前语言，已归一化成 "en" / "it" / "zh" 之一（见 <see cref="Normalize"/>）。</summary>
    static string _language = "en";

    /// <summary>
    /// 设置里可选的语言代码（"" = 跟随 Windows）。顺序就是下拉项的显示顺序，
    /// 设置窗口用它生成列表，不要另写一份。
    /// </summary>
    public static readonly string[] Languages = ["", "zh-CN", "en", "it"];

    /// <param name="setting">""（跟随 Windows）、"zh-CN"、"en" 或 "it"。</param>
    public static void Init(string? setting)
    {
        // "" = 跟随 Windows：取当前界面区域性，所以中文系统上默认就是简体中文。
        string code = string.IsNullOrEmpty(setting) ? CultureInfo.CurrentUICulture.TwoLetterISOLanguageName : setting;
        _language = Normalize(code);
    }

    /// <summary>
    /// 把任意语言代码归一化成"有译表的三选一"。只看前缀：zh / zh-CN / zh-Hans 都算简体中文
    /// （只有一份中文表，繁体区域也用它，总比掉回英文可用）；其余不认识的一律英文。
    /// </summary>
    static string Normalize(string code) =>
        code.Length >= 2 && code[..2].Equals("zh", StringComparison.OrdinalIgnoreCase) ? "zh"
        : code.Equals("it", StringComparison.OrdinalIgnoreCase) ? "it"
        : "en";

    /// <summary>
    /// 语言下拉项的文字：语言名一律用它自己的语言写（换错了语言也认得回来，同 macOS）。
    /// "" = 跟随 Windows，这一项要跟着当前界面语言翻译，所以走 <see cref="T(string)"/>。
    /// </summary>
    public static string LanguageName(string code) => code switch
    {
        "zh-CN" => "简体中文",
        "it" => "Italiano",
        "en" => "English",
        _ => T("Same as Windows"),
    };

    static Dictionary<string, string>? Table => _language switch
    {
        "zh" => Zh,
        "it" => It,
        _ => null,
    };

    public static string T(string english) => Table is { } table && table.TryGetValue(english, out var translated) ? translated : english;

    /// <summary>Same, then <see cref="string.Format(string, object[])"/> with the arguments.</summary>
    public static string T(string english, params object[] args) => string.Format(CultureInfo.CurrentCulture, T(english), args);

    /// <summary>
    /// 自检（<c>--selftest</c>）用：中文表的完整性问题清单，空表示没问题。
    /// 意大利语表的 key 就是源文本的完整清单，漏一条界面上就会露出英文；
    /// 另外每条译文必须原样保留 <c>{n}</c> 占位符，否则 <see cref="T(string, object[])"/> 会抛格式化异常。
    /// </summary>
    public static IReadOnlyList<string> ChineseTableProblems()
    {
        var problems = It.Keys.Where(english => !Zh.ContainsKey(english)).Select(english => $"missing: {english}").ToList();
        foreach (var (english, chinese) in Zh)
        {
            if (string.IsNullOrWhiteSpace(chinese))
            {
                problems.Add($"empty: {english}");
                continue;
            }
            if (!Placeholders(english).SequenceEqual(Placeholders(chinese))) problems.Add($"placeholders: {english} -> {chinese}");
        }
        return problems;
    }

    static IEnumerable<string> Placeholders(string text) =>
        Regex.Matches(text, @"\{\d+\}").Select(match => match.Value).Order();

    static readonly Dictionary<string, string> It = new()
    {
        // Dock menus
        ["Open"] = "Apri",
        ["Empty Recycle Bin"] = "Svuota il Cestino",
        ["Recycle Bin"] = "Cestino",
        ["Show in File Explorer"] = "Mostra in Esplora file",
        ["File Explorer"] = "Esplora file",
        ["Remove from Dock"] = "Rimuovi dal Dock",
        ["Remove"] = "Rimuovi",
        ["Options"] = "Opzioni",
        ["Keep in Dock"] = "Mantieni nel Dock",
        ["Open at Login"] = "Apri all'avvio",
        ["Run as Administrator"] = "Esegui come amministratore",
        ["Recent"] = "Recenti",
        ["New Window"] = "Nuova finestra",
        ["New Window as Administrator"] = "Nuova finestra come amministratore",
        ["Open as Administrator"] = "Apri come amministratore",
        ["Show All Windows"] = "Mostra tutte le finestre",
        ["Hide"] = "Nascondi",
        ["Quit"] = "Esci",
        ["{0} Settings…"] = "Impostazioni di {0}…",
        ["Start with Windows"] = "Avvia con Windows",
        ["Launch {0} automatically when you sign in"] = "Avvia {0} automaticamente all'accesso",
        ["Quit {0}"] = "Esci da {0}",
        // Stack
        ["This folder is empty"] = "La cartella è vuota",
        ["Open \"{0}\" in File Explorer"] = "Apri «{0}» in Esplora file",
        // Displays
        ["Display {0} ({1} × {2})"] = "Schermo {0} ({1} × {2})",
        ["Display {0} ({1} × {2}), primary"] = "Schermo {0} ({1} × {2}), principale",
        // Settings
        ["{0} Settings"] = "Impostazioni di {0}",
        ["Appearance"] = "Aspetto",
        ["Appearance mode"] = "Modalità aspetto",
        ["Choose Light, Dark, or follow the Windows theme"] = "Scegli Chiaro, Scuro o segui il tema di Windows",
        ["Follow system"] = "Segui il sistema",
        ["Light"] = "Chiaro",
        ["Dark"] = "Scuro",
        ["Icon size"] = "Dimensione delle icone",
        ["Magnify icons under the pointer"] = "Ingrandimento al passaggio del mouse",
        ["Grow icons smoothly as the pointer moves across the Dock"] = "Ingrandisce le icone in modo fluido quando il puntatore scorre sul Dock",
        ["Magnification ratio"] = "Rapporto di ingrandimento",
        ["Resting size of Dock icons"] = "Dimensione a riposo delle icone del Dock",
        ["How much an icon grows under the pointer"] = "Quanto cresce un'icona sotto il puntatore",
        ["Position"] = "Posizione",
        ["Position on screen"] = "Posizione sullo schermo",
        ["Bottom"] = "Basso",
        ["Top"] = "Alto",
        ["Dock position"] = "Posizione del Dock",
        ["Place the Dock at the top or bottom of the screen"] = "Posiziona il Dock in alto o in basso sullo schermo",
        ["Settings"] = "Impostazioni",
        ["Keep the Dock hidden until the pointer reaches the screen edge"] = "Mantieni il Dock nascosto finché il puntatore non raggiunge il bordo dello schermo",
        ["Keep resident when a window is maximized"] = "Resta visibile con una finestra ingrandita",
        ["When Auto Hide is off: keep the Dock visible while windows are maximized and reserve its space. Turn off to keep it visible only on the desktop."] = "Con Nascondi automaticamente disattivato: se attivo il Dock resta visibile con finestre ingrandite e riserva il suo spazio; se disattivo resta visibile solo sul desktop.",
        ["Allow edge reveal while only on desktop"] = "Consenti la comparsa dal bordo con finestre ingrandite",
        ["Only applies to desktop-only mode: hovering the screen edge temporarily shows the Dock above windows without reserving space."] = "Solo modalità solo desktop: passando sul bordo dello schermo il Dock compare temporaneamente senza riservare spazio.",
        ["Distance from screen edge"] = "Distanza dal bordo dello schermo",
        ["Distance between the Dock plate and the screen edge (with a same-edge taskbar: taskbar thickness + this distance)."] = "Distanza tra il Dock e il bordo dello schermo.",
        ["Desktop exit style"] = "Stile di uscita (solo desktop)",
        ["Slide out"] = "Scorrimento",
        ["Instant hide"] = "Nascondi subito",
        ["Only applies to desktop-only mode: how the Dock leaves after a maximized window hides it or edge reveal ends."] = "Solo modalità solo desktop: il Dock scorre fuori o si nasconde subito.",
        ["Only applies to desktop-only mode (with a same-edge taskbar: taskbar thickness + this distance)."] = "Si applica solo alla modalità solo desktop (con taskbar sullo stesso bordo: spessore taskbar + questa distanza).",
        ["Left"] = "Sinistra",
        ["Right"] = "Destra",
        ["Hide automatically"] = "Nascondi automaticamente",
        ["Keep the Dock hidden until the pointer reaches the top edge"] = "Mantieni il Dock nascosto finché il puntatore non raggiunge il bordo superiore",
        ["Dock"] = "Dock",
        ["Dock display"] = "Schermo del Dock",
        ["Which display the Dock stays on"] = "Lo schermo su cui resta il Dock",
        ["Primary"] = "Principale",
        ["{0} (disconnected)"] = "{0} (scollegato)",
        ["Follow the pointer to the top edge of another display"] = "Segui il puntatore sul bordo superiore di un altro schermo",
        ["Show the Dock on the display whose top edge the pointer reaches"] = "Mostra il Dock sullo schermo il cui bordo superiore viene raggiunto dal puntatore",
        ["System"] = "Sistema",
        ["Game Mode"] = "Modalità gioco",
        ["Game Mode: no notification bouncing"] = "Modalità gioco: nessun rimbalzo delle notifiche",
        ["Suppress notification bouncing (and keep the Dock from lingering for notifications)"] = "Sopprime il rimbalzo delle notifiche.",
        ["Shortcut: {0}"] = "Scorciatoia: {0}",
        ["Features"] = "Funzioni",
        ["Music island"] = "Isola musicale",
        ["Gaming"] = "Gioco",
        ["Minimize"] = "Riduci a icona",
        ["Checking…"] = "Controllo…",
        ["Downloading…"] = "Download…",
        ["Installing…"] = "Avvio…",
        ["Show a compact now-playing island at the top while media is playing"] = "Mostra in alto una compatta isola di riproduzione durante la riproduzione",
        ["Quick actions"] = "Azioni rapide",
        ["Add app to Dock…"] = "Aggiungi app al Dock…",
        ["Add web app…"] = "Aggiungi app web…",
        ["Add app to Launchpad"] = "Aggiungi app al Launchpad",
        ["Version {0}"] = "Versione {0}",
        ["About"] = "Informazioni",
        ["Software Update"] = "Aggiornamento software",
        ["Check for and install new versions"] = "Controlla e installa nuove versioni",
        ["Check for updates"] = "Controlla aggiornamenti",
        ["Checking for updates…"] = "Controllo aggiornamenti…",
        ["Up to date"] = "Già aggiornato",
        ["Update available: v{0}"] = "Nuova versione disponibile: v{0}",
        ["Download and install"] = "Scarica e installa",
        ["Downloading update… {0}%"] = "Download aggiornamento… {0}%",
        ["Starting installer…"] = "Avvio del programma di installazione…",
        ["Update check failed: {0}"] = "Controllo aggiornamenti non riuscito: {0}",
        ["Retry"] = "Riprova",
        ["Check for updates automatically"] = "Controlla aggiornamenti automaticamente",
        ["Check in the background when the app opens, and only notify when a new version is available"] = "Controlla in background all'avvio e avvisa solo se è disponibile una nuova versione",
        ["GitHub Repository"] = "Repository GitHub",
        ["View source code"] = "Visualizza codice sorgente",
        ["Copy version information"] = "Copia informazioni versione",
        ["Update available"] = "Aggiornamento disponibile",
        ["{0} {1} is available — open Settings → About to install."] = "{0} {1} è disponibile — apri Impostazioni → Informazioni per installarlo.",
        ["Unable to get update information"] = "Impossibile ottenere le informazioni sull'aggiornamento",
        ["Request timed out"] = "Timeout della richiesta",
        ["The update manifest is missing a SHA-256 checksum"] = "Il manifest dell'aggiornamento non contiene un checksum SHA-256",
        ["SHA-256 mismatch (expected {0}, actual {1})"] = "Checksum SHA-256 non corrispondente (atteso {0}, effettivo {1})",
        ["The update package signature could not be verified: {0}"] = "Impossibile verificare la firma del pacchetto di aggiornamento: {0}",
        ["Search"] = "Cerca",
        ["Loading…"] = "Caricamento…",
        ["No Results"] = "Nessun risultato",
        ["Dev builds do not install updates automatically"] = "Le build di sviluppo non installano aggiornamenti automaticamente",
        ["Turn Game Mode on while a full-screen app is in front"] = "Attiva con un'app a schermo intero in primo piano",
        ["Turns on automatically while a full-screen app or a game recognised by Game Bar is in front"] = "Si attiva con un'app a schermo intero o un gioco Game Bar in primo piano",
        ["Show the music island while something is playing"] = "Mostra l'isola musicale durante la riproduzione",
        ["Music island position"] = "Posizione dell'isola musicale",
        ["Where the island appears: follow the Dock, or pin it to the top or bottom"] = "Dove appare l'isola: segue il Dock oppure resta in alto o in basso",
        ["Auto (follow Dock)"] = "Automatico (segue il Dock)",
        ["Game Mode shortcut: {0}"] = "Scorciatoia della modalità gioco: {0}",
        ["Game Mode: recognised as a game"] = "Modalità gioco: riconosciuto come gioco da Game Bar",
        ["Game Mode: treat this app as a game"] = "Modalità gioco: considera questa app un gioco",
        ["On · {0}"] = "Attivo · {0}",
        ["Off · notification bouncing is back"] = "Disattivato · le notifiche tornano a pulsare",
        ["turned on by hand"] = "attivata a mano",
        ["full-screen app"] = "app a schermo intero",
        ["game window: {0}"] = "finestra di gioco: {0}",
        ["unknown"] = "sconosciuto",
        ["Game Mode: on · click to turn off"] = "Modalità gioco: attiva · clic per disattivare",
        ["Game Mode: off · click to turn on"] = "Modalità gioco: disattivata · clic per attivare",
        ["Language"] = "Lingua",
        ["Change the language used by menus and this window"] = "Cambia la lingua di menu e finestra",
        ["Same as Windows"] = "Come Windows",
        ["English"] = "English",
        ["Italiano"] = "Italiano",
        ["Close"] = "Chiudi",
        ["Settings could not be saved. Check disk space or permissions."] = "Impossibile salvare le impostazioni. Controlla spazio su disco o autorizzazioni.",
        ["Changes could not be saved. The config file may be locked or read-only."] = "Impossibile salvare le modifiche. Il file di configurazione potrebbe essere bloccato o di sola lettura.",
        ["Enter a whole number between {0} and {1}"] = "Inserisci un numero intero tra {0} e {1}",
    };

    /// <summary>
    /// 简体中文。术语照 macOS 官方中文：Dock = 程序坞、文件资源管理器（Windows 的 Finder 位）、
    /// 回收站，Quit = 退出，Keep in Dock = 在程序坞中保留。key 与 <see cref="It"/> 一一对应，顺序也照它排，
    /// 新增译文时两边一起加（<c>--selftest</c> 会检查有没有漏）。
    /// </summary>
    static readonly Dictionary<string, string> Zh = new()
    {
        // Dock 菜单
        ["Open"] = "打开",
        ["Empty Recycle Bin"] = "清空回收站",
        ["Recycle Bin"] = "回收站",
        ["Show in File Explorer"] = "在文件资源管理器中显示",
        ["File Explorer"] = "文件资源管理器",
        ["Remove from Dock"] = "从程序坞中移除",
        ["Remove"] = "移除",
        ["Options"] = "选项",
        ["Keep in Dock"] = "在程序坞中保留",
        ["Open at Login"] = "登录时打开",
        ["Run as Administrator"] = "以管理员身份运行",
        ["Recent"] = "最近使用",
        ["New Window"] = "新建窗口",
        ["New Window as Administrator"] = "以管理员身份新建窗口",
        ["Open as Administrator"] = "以管理员身份打开",
        ["Show All Windows"] = "显示所有窗口",
        ["Hide"] = "隐藏",
        ["Quit"] = "退出",
        ["{0} Settings…"] = "{0} 设置…",
        ["Start with Windows"] = "开机时启动",
        ["Launch {0} automatically when you sign in"] = "登录 Windows 时自动启动 {0}",
        ["Quit {0}"] = "退出 {0}",
        // 文件夹栈
        ["This folder is empty"] = "此文件夹为空",
        ["Open \"{0}\" in File Explorer"] = "在文件资源管理器中打开“{0}”",
        // 显示器
        ["Display {0} ({1} × {2})"] = "显示器 {0}（{1} × {2}）",
        ["Display {0} ({1} × {2}), primary"] = "显示器 {0}（{1} × {2}），主显示器",
        // 设置
        ["{0} Settings"] = "{0} 设置",
        ["Appearance"] = "外观",
        ["Appearance mode"] = "外观模式",
        ["Choose Light, Dark, or follow the Windows theme"] = "选择浅色、深色，或跟随 Windows 主题",
        ["Follow system"] = "跟随系统",
        ["Light"] = "浅色",
        ["Dark"] = "深色",
        ["Icon size"] = "图标大小",
        ["Magnify icons under the pointer"] = "指针经过时放大图标",
        ["Grow icons smoothly as the pointer moves across the Dock"] = "指针移过程序坞时图标平滑放大",
        ["Magnification ratio"] = "悬停放大比例",
        ["Resting size of Dock icons"] = "程序坞 图标的静止尺寸",
        ["How much an icon grows under the pointer"] = "悬停时图标相对静止尺寸的放大比例",
        ["Position"] = "位置",
        ["Position on screen"] = "屏幕位置",
        ["Bottom"] = "底部",
        ["Top"] = "顶部",
        ["Dock position"] = "程序坞位置",
        ["Place the Dock at the top or bottom of the screen"] = "把程序坞放在屏幕顶部或底部",
        ["Settings"] = "设置",
        ["Keep the Dock hidden until the pointer reaches the screen edge"] = "指针移到屏幕边缘之前保持程序坞隐藏",
        ["Keep resident when a window is maximized"] = "窗口最大化时也保持常驻",
        ["When Auto Hide is off: keep the Dock visible while windows are maximized and reserve its space. Turn off to keep it visible only on the desktop."] = "关闭自动隐藏时生效：开启则最大化时也常驻并预留位置；关闭则仅在桌面常驻。",
        ["Allow edge reveal while only on desktop"] = "最大化窗口让 程序坞 收起后允许碰边缘临时呼出",
        ["Only applies to desktop-only mode: hovering the screen edge temporarily shows the Dock above windows without reserving space."] = "仅桌面常驻模式生效：指针移到屏幕边缘时临时呼出程序坞，不占用工作区。",
        ["Distance from screen edge"] = "离屏幕边缘距离",
        ["Distance between the Dock plate and the screen edge (with a same-edge taskbar: taskbar thickness + this distance)."] = "程序坞与屏幕边缘的距离。",
        ["Desktop exit style"] = "退场方式",
        ["Slide out"] = "滑动收回",
        ["Instant hide"] = "直接隐藏",
        ["Only applies to desktop-only mode: how the Dock leaves after a maximized window hides it or edge reveal ends."] = "仅桌面常驻模式生效：程序坞滑动收回还是直接隐藏。",
        ["Only applies to desktop-only mode (with a same-edge taskbar: taskbar thickness + this distance)."] = "仅桌面常驻模式生效；同边有任务栏时：任务栏厚度 + 这个距离。",
        ["Left"] = "左侧",
        ["Right"] = "右侧",
        ["Hide automatically"] = "自动隐藏",
        ["Keep the Dock hidden until the pointer reaches the top edge"] = "指针移到屏幕顶边之前保持程序坞隐藏",
        ["Dock"] = "程序坞",
        ["Dock display"] = "程序坞所在显示器",
        ["Which display the Dock stays on"] = "程序坞固定显示在哪台显示器",
        ["Primary"] = "主显示器",
        ["{0} (disconnected)"] = "{0}（未连接）",
        ["Follow the pointer to the top edge of another display"] = "跟随指针移到另一台显示器的顶边",
        ["Show the Dock on the display whose top edge the pointer reaches"] = "在指针移到顶边的显示器上显示程序坞",
        ["System"] = "系统",
        ["Game Mode"] = "打游戏勿扰模式",
        ["Game Mode: no notification bouncing"] = "打游戏勿扰模式：消息不弹呼吸",
        ["Suppress notification bouncing (and keep the Dock from lingering for notifications)"] = "屏蔽消息弹跳，程序坞不再因通知停留。",
        ["Shortcut: {0}"] = "快捷键：{0}",
        ["Features"] = "功能",
        ["Music island"] = "音乐灵动岛",
        ["Gaming"] = "游戏",
        ["Minimize"] = "最小化",
        ["Checking…"] = "检查中…",
        ["Downloading…"] = "下载中…",
        ["Installing…"] = "安装中…",
        ["Show a compact now-playing island at the top while media is playing"] = "正在播放媒体时在屏幕顶部显示紧凑的播放灵动岛",
        ["Quick actions"] = "快捷操作",
        ["Add app to Dock…"] = "添加到程序坞…",
        ["Add web app…"] = "添加网页应用…",
        ["Add app to Launchpad"] = "添加应用到启动台",
        ["Version {0}"] = "版本 {0}",
        ["About"] = "关于",
        ["Software Update"] = "软件更新",
        ["Check for and install new versions"] = "检查并安装新版本",
        ["Check for updates"] = "检查更新",
        ["Checking for updates…"] = "正在检查更新…",
        ["Up to date"] = "当前已是最新版本",
        ["Update available: v{0}"] = "发现新版本 v{0}",
        ["Download and install"] = "下载并安装",
        ["Downloading update… {0}%"] = "正在下载更新… {0}%",
        ["Starting installer…"] = "正在启动安装程序…",
        ["Update check failed: {0}"] = "检查更新失败：{0}",
        ["Retry"] = "重试",
        ["Check for updates automatically"] = "自动检查更新",
        ["Check in the background when the app opens, and only notify when a new version is available"] = "打开应用时在后台检查，有新版本再提醒你",
        ["GitHub Repository"] = "GitHub 仓库",
        ["View source code"] = "查看源代码",
        ["Copy version information"] = "复制版本信息",
        ["Update available"] = "有新版本可用",
        ["{0} {1} is available — open Settings → About to install."] = "{0} {1} 可用，请打开设置 → 关于 安装更新。",
        ["Unable to get update information"] = "无法获取更新信息",
        ["Request timed out"] = "请求超时",
        ["The update manifest is missing a SHA-256 checksum"] = "更新清单缺少 SHA-256 校验值",
        ["SHA-256 mismatch (expected {0}, actual {1})"] = "SHA-256 不匹配（期望 {0}，实际 {1}）",
        ["The update package signature could not be verified: {0}"] = "无法验证更新包的签名：{0}",
        ["Search"] = "搜索",
        ["Loading…"] = "正在载入…",
        ["No Results"] = "没有结果",
        ["Dev builds do not install updates automatically"] = "开发构建不执行自动更新安装",
        ["Turn Game Mode on while a full-screen app is in front"] = "全屏应用在前台时自动开启",
        ["Turns on automatically while a full-screen app or a game recognised by Game Bar is in front"] = "全屏应用或 Game Bar 识别的游戏在前台时自动开启",
        ["Show the music island while something is playing"] = "正在播放时显示音乐灵动岛",
        ["Music island position"] = "音乐灵动岛位置",
        ["Where the island appears: follow the Dock, or pin it to the top or bottom"] = "灵动岛出现的位置：跟随程序坞，或固定在顶部/底部",
        ["Auto (follow Dock)"] = "自动（跟随程序坞）",
        ["Game Mode shortcut: {0}"] = "打游戏勿扰模式快捷键：{0}",
        ["Game Mode: recognised as a game"] = "打游戏勿扰：Game Bar 已识别为游戏",
        ["Game Mode: treat this app as a game"] = "打游戏勿扰：这个应用算游戏",
        ["On · {0}"] = "已开启 · {0}",
        ["Off · notification bouncing is back"] = "已关闭 · 消息恢复呼吸提醒",
        ["turned on by hand"] = "手动开启",
        ["full-screen app"] = "检测到全屏应用",
        ["game window: {0}"] = "检测到游戏窗口：{0}",
        ["unknown"] = "未知",
        ["Game Mode: on · click to turn off"] = "打游戏勿扰：已开启 · 点击关闭",
        ["Game Mode: off · click to turn on"] = "打游戏勿扰：已关闭 · 点击开启",
        ["Language"] = "语言",
        ["Change the language used by menus and this window"] = "更改菜单和本窗口使用的语言",
        ["Same as Windows"] = "跟随 Windows",
        ["English"] = "English",
        ["Italiano"] = "Italiano",
        ["Close"] = "关闭",
        ["Settings could not be saved. Check disk space or permissions."] = "设置未能保存，请检查磁盘空间或权限",
        ["Changes could not be saved. The config file may be locked or read-only."] = "更改未能保存，配置文件可能被占用或只读。",
        ["Enter a whole number between {0} and {1}"] = "请输入 {0} 到 {1} 之间的整数",
    };
}
