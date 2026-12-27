using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Drawing;
using System.Diagnostics;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

static class Program
{
    [STAThread] static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        string save = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DELTARUNE");
        string gameDirArg = null;
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--save-dir") { save = Path.GetFullPath(args[++i]); }
            else if (args[i] == "--game-dir") { gameDirArg = Path.GetFullPath(args[++i]); }
        }
        bool fresh;
        using (var mutex = new Mutex(true, "Local\\DeltaruneLocalTrainerV1", out fresh))
        {
            if (!fresh) { MessageBox.Show("修改器已在运行，请切换到已有窗口。", "DELTARUNE"); return; }
            Application.Run(new Trainer(save, gameDirArg));
        }
    }
}

sealed class Trainer : Form
{
    const string UtmtDownloadUrl = "https://github.com/UnderminersTeam/UndertaleModTool/releases/download/0.9.2.0/UTMT_CLI_v0.9.2.0-Windows.zip";
    static readonly byte[] PatchMarkerBytes = Encoding.ASCII.GetBytes("codex_trainer_control.ini");

    readonly string save;
    readonly string configPath;
    string gameDir = "";
    bool autoDetectDir = true;
    bool updatingDirUi;
    bool patching;
    int scanVersion;
    int totalChapters = -1;
    int patchedChapters = -1;
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
    readonly Label state = new Label(), live = new Label(), notice = new Label(), dirStatus = new Label();
    readonly CheckBox hpLock = new CheckBox(), god = new CheckBox(), tpLock = new CheckBox();
    readonly NumericUpDown hp = new NumericUpDown(), df = new NumericUpDown(), gold = new NumericUpDown(), tp = new NumericUpDown();
    readonly ComboBox party = new ComboBox(), dirMode = new ComboBox();
    readonly TextBox dirBox = new TextBox();
    readonly Button browseBtn = new Button(), detectBtn = new Button(), installBtn = new Button(), restoreBtn = new Button();
    readonly List<Button> actions = new List<Button>();
    readonly Color ink = Color.FromArgb(228,235,245), muted = Color.FromArgb(159,176,197), accent = Color.FromArgb(110,231,183), warn = Color.FromArgb(251,191,36);
    long seq = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    int op, target; decimal val;
    bool ready, battle, closing;
    int chapter;
    DateTime sent;
    Dictionary<string,string> status = new Dictionary<string,string>();

    public Trainer(string path, string gameDirArg)
    {
        save = path;
        configPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "trainer_config.ini");
        Text = "DELTARUNE · 本地修改器";
        ClientSize = new Size(780,758); MinimumSize = Size; MaximumSize = Size;
        StartPosition = FormStartPosition.CenterScreen; MaximizeBox = false;
        BackColor = Color.FromArgb(15,22,33); ForeColor = ink;
        Font = new Font("Microsoft YaHei UI",10F); AutoScaleMode = AutoScaleMode.Dpi;
        Label title = LabelAt("DELTARUNE",24,18,500,36); title.Font = new Font("Segoe UI",23F,FontStyle.Bold);
        LabelAt("本地控制台  /  免费 · 无需联网",26,62,600,26).ForeColor = muted;
        state.SetBounds(26,101,725,30); state.ForeColor = accent; Controls.Add(state);
        live.SetBounds(26,137,725,78); live.Font = new Font("Microsoft YaHei UI",10F); Controls.Add(live);
        LabelAt("持续效果",26,230,150,25).ForeColor = muted;
        Check(hpLock,"全队锁血（保持满血）",26,265);
        Check(god,"无敌（拦截常规伤害）",290,265);
        Check(tpLock,"锁定 TP",560,265);
        LabelAt("修改目标",26,318,85,28);
        party.SetBounds(116,315,236,30); party.DropDownStyle = ComboBoxStyle.DropDownList;
        party.Items.AddRange(new object[]{"当前队伍全部角色","Kris","Susie","Ralsei","Noelle"}); party.SelectedIndex=0; Controls.Add(party);
        LabelAt("仅修改当前在队角色",370,318,350,28).ForeColor=muted;
        Row("生命",hp,99999,999,363);
        ButtonAt("设置当前生命",300,360,143,34,delegate { Command(1,hp.Value); });
        ButtonAt("设为生命上限并回满",455,360,221,34,delegate { Command(2,hp.Value); });
        Row("基础防御",df,9999,99,410);
        ButtonAt("设置防御",300,407,143,34,delegate { Command(3,df.Value); });
        ButtonAt("全队回满生命",455,407,221,34,delegate { Command(6,0); });
        Row("暗世界金钱",gold,9999999,99999,457);
        ButtonAt("设置金钱",300,454,143,34,delegate { Command(4,gold.Value); });
        Row("TP 百分比",tp,100,100,504);
        ButtonAt("立即设置 TP",300,501,143,34,delegate { Command(5,tp.Value); });
        tp.ValueChanged += delegate { WriteControl(false); };
        LabelAt("TP 只在战斗中生效；锁定值跟随此输入框。",455,504,305,40).ForeColor=muted;

        LabelAt("游戏目录",26,554,85,28).ForeColor = muted;
        dirMode.SetBounds(116,551,128,30); dirMode.DropDownStyle = ComboBoxStyle.DropDownList;
        dirMode.Items.AddRange(new object[]{"自动检测","手动指定"});
        dirMode.SelectedIndexChanged += delegate { OnDirModeChanged(); };
        Controls.Add(dirMode);
        dirStatus.SetBounds(256,554,498,28); dirStatus.ForeColor = muted; Controls.Add(dirStatus);

        dirBox.SetBounds(26,588,530,30);
        dirBox.BackColor = Color.FromArgb(30,42,58); dirBox.ForeColor = ink; dirBox.BorderStyle = BorderStyle.FixedSingle;
        dirBox.KeyDown += delegate(object s, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; ApplyManualDirInput(); }
        };
        dirBox.Leave += delegate { if (!autoDetectDir) ApplyManualDirInput(); };
        Controls.Add(dirBox);

        StyleButton(browseBtn, "浏览...", 566, 586, 86, 32, delegate { BrowseGameDir(); });
        StyleButton(detectBtn, "重新检测", 662, 586, 92, 32, delegate { RefreshGameDir(true); });

        notice.SetBounds(26,632,728,42); notice.ForeColor=muted; Controls.Add(notice);
        ButtonAt("启动游戏",26,686,124,36,delegate { Launch(); },false);
        StyleButton(installBtn,"安装补丁",162,686,134,36,delegate { InstallPatch(); });
        StyleButton(restoreBtn,"恢复原文件",308,686,134,36,delegate { Restore(); });
        ButtonAt("关闭全部效果",454,686,146,36,delegate { Disable(); },false);
        ButtonAt("使用说明",612,686,142,36,delegate { OpenReadme(); },false);
        Label author = LabelAt("By Zest-Stack",26,730,150,22); author.ForeColor = muted;
        LinkLabel github = new LinkLabel { Text = "GitHub: github.com/Zest-Stack", AutoSize = true, LinkColor = accent, BackColor = BackColor };
        github.SetBounds(170,730,300,22); github.Click += delegate { Process.Start(new ProcessStartInfo("https://github.com/Zest-Stack") { UseShellExecute = true }); }; Controls.Add(github);

        LoadConfig(gameDirArg);
        RefreshGameDir(false);

        FormClosing += delegate { closing=true; timer.Stop(); WriteControl(true); };
        timer.Interval=500; timer.Tick+=delegate { Poll(); }; timer.Start();
        notice.Text="首次使用请先确认游戏目录并点击“安装补丁”，再启动游戏进入章节。";
        Poll();
    }

    void OpenReadme()
    {
        string p = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "使用说明.txt");
        if (File.Exists(p)) Process.Start(new ProcessStartInfo(p) { UseShellExecute = true });
        else MessageBox.Show("首次使用步骤：\n1. 确认下方已检测到正确的 DELTARUNE 游戏目录（或手动浏览选择）。\n2. 关闭游戏后点击“安装补丁”（会自动备份原文件，不修改存档）。\n3. 点击“启动游戏”并进入第 1～5 章读档，显示“已连接”后即可修改数值。", Text);
    }

    Label LabelAt(string text,int x,int y,int w,int h) { var l=new Label{Text=text}; l.SetBounds(x,y,w,h);Controls.Add(l);return l; }
    void Check(CheckBox box,string text,int x,int y) { box.Text=text; box.SetBounds(x,y,260,30); Controls.Add(box);box.CheckedChanged+=delegate{WriteControl(false);}; }
    void Row(string text,NumericUpDown n,decimal max,decimal value,int y)
    {
        LabelAt(text,26,y,130,28); n.SetBounds(166,y-3,120,32); n.Maximum=max;n.Minimum=text=="生命"?1:0;n.Value=value;n.ThousandsSeparator=true;
        n.BackColor=Color.FromArgb(30,42,58);n.ForeColor=ink;Controls.Add(n);
    }
    void StyleButton(Button b,string text,int x,int y,int w,int h,Action action)
    {
        b.Text=text; b.FlatStyle=FlatStyle.Flat; b.BackColor=Color.FromArgb(30,44,62); b.ForeColor=ink;
        b.FlatAppearance.BorderColor=Color.FromArgb(66,86,110); b.SetBounds(x,y,w,h);
        b.Click+=delegate{try{action();}catch(Exception e){notice.Text=e.Message;}};
        Controls.Add(b);
    }
    void ButtonAt(string text,int x,int y,int w,int h,Action action,bool command=true)
    {
        var b=new Button();
        StyleButton(b,text,x,y,w,h,action);
        if(command)actions.Add(b);
    }

    static string NormalizeDir(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        try { return Path.GetFullPath(path.Trim().Trim('"')).TrimEnd('\\', '/'); }
        catch { return path.Trim().Trim('"'); }
    }

    static bool IsValidGameDir(string dir)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return false;
        if (File.Exists(Path.Combine(dir, "DELTARUNE.exe"))) return true;
        for (int ch = 1; ch <= 5; ch++)
        {
            if (File.Exists(Path.Combine(dir, "chapter" + ch + "_windows\\data.win"))) return true;
        }
        return false;
    }

    static bool FileContainsAscii(string path, byte[] needle)
    {
        try
        {
            const int chunkSize = 1024 * 1024;
            int overlap = needle.Length - 1;
            byte[] buf = new byte[chunkSize + overlap];
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                int carry = 0;
                int read;
                while ((read = fs.Read(buf, carry, chunkSize)) > 0)
                {
                    int total = carry + read;
                    int limit = total - needle.Length;
                    for (int i = 0; i <= limit; i++)
                    {
                        if (buf[i] != needle[0]) continue;
                        int j = 1;
                        while (j < needle.Length && buf[i + j] == needle[j]) j++;
                        if (j == needle.Length) return true;
                    }
                    if (total >= overlap)
                    {
                        Buffer.BlockCopy(buf, total - overlap, buf, 0, overlap);
                        carry = overlap;
                    }
                    else
                    {
                        carry = total;
                    }
                }
            }
        }
        catch { }
        return false;
    }

    void StartPatchStatusScan()
    {
        int ver = Interlocked.Increment(ref scanVersion);
        string dir = NormalizeDir(gameDir);
        totalChapters = -1;
        patchedChapters = -1;
        UpdateDirStatus();
        if (!IsValidGameDir(dir)) return;
        ThreadPool.QueueUserWorkItem(delegate
        {
            int total = 0, patched = 0;
            for (int ch = 1; ch <= 5; ch++)
            {
                string f = Path.Combine(dir, "chapter" + ch + "_windows\\data.win");
                if (!File.Exists(f)) continue;
                total++;
                if (FileContainsAscii(f, PatchMarkerBytes)) patched++;
            }
            if (closing || IsDisposed) return;
            try
            {
                BeginInvoke((Action)delegate
                {
                    if (ver != scanVersion || closing) return;
                    totalChapters = total;
                    patchedChapters = patched;
                    UpdateDirStatus();
                });
            }
            catch { }
        });
    }

    static string DetectGameDir()
    {
        var candidates = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Action<string> addCandidate = delegate(string p)
        {
            string n = NormalizeDir(p);
            if (n.Length > 0 && seen.Add(n)) candidates.Add(n);
        };

        try
        {
            foreach (var p in Process.GetProcessesByName("DELTARUNE"))
            {
                try
                {
                    if (!p.HasExited && p.MainModule != null && !string.IsNullOrEmpty(p.MainModule.FileName))
                        addCandidate(Path.GetDirectoryName(p.MainModule.FileName));
                }
                catch { }
            }
        }
        catch { }

        string[] uninstallKeys = {
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Steam App 1671210",
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Steam App 1671210"
        };
        foreach (string sub in uninstallKeys)
        {
            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(sub))
                {
                    if (key != null)
                    {
                        string loc = key.GetValue("InstallLocation") as string;
                        if (!string.IsNullOrEmpty(loc)) addCandidate(loc);
                    }
                }
            }
            catch { }
        }

        var steamRoots = new List<string>();
        Action<RegistryKey, string, string> readSteamReg = delegate(RegistryKey hive, string subKey, string valueName)
        {
            try
            {
                using (var key = hive.OpenSubKey(subKey))
                {
                    if (key != null)
                    {
                        string valStr = key.GetValue(valueName) as string;
                        if (!string.IsNullOrEmpty(valStr)) steamRoots.Add(valStr.Replace('/', '\\'));
                    }
                }
            }
            catch { }
        };
        readSteamReg(Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath");
        readSteamReg(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath");
        readSteamReg(Registry.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath");

        foreach (string steamRoot in steamRoots)
        {
            addCandidate(Path.Combine(steamRoot, @"steamapps\common\DELTARUNE"));
            string[] vdfs = {
                Path.Combine(steamRoot, @"steamapps\libraryfolders.vdf"),
                Path.Combine(steamRoot, @"config\libraryfolders.vdf")
            };
            foreach (string vdf in vdfs)
            {
                if (!File.Exists(vdf)) continue;
                try
                {
                    string content = File.ReadAllText(vdf);
                    foreach (Match m in Regex.Matches(content, "\"path\"\\s*\"([^\"]+)\"", RegexOptions.IgnoreCase))
                    {
                        string lib = m.Groups[1].Value.Replace("\\\\", "\\").Replace('/', '\\');
                        addCandidate(Path.Combine(lib, @"steamapps\common\DELTARUNE"));
                    }
                }
                catch { }
            }
        }

        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady) continue;
                string r = drive.RootDirectory.FullName;
                addCandidate(Path.Combine(r, @"Steam\steamapps\common\DELTARUNE"));
                addCandidate(Path.Combine(r, @"SteamLibrary\steamapps\common\DELTARUNE"));
                addCandidate(Path.Combine(r, @"Program Files (x86)\Steam\steamapps\common\DELTARUNE"));
                addCandidate(Path.Combine(r, @"Program Files\Steam\steamapps\common\DELTARUNE"));
                addCandidate(Path.Combine(r, @"Games\DELTARUNE"));
                addCandidate(Path.Combine(r, @"DELTARUNE"));
            }
        }
        catch { }

        foreach (string c in candidates)
        {
            if (IsValidGameDir(c)) return c;
        }
        return "";
    }

    string WritableBaseDir()
    {
        try
        {
            string probe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ".cdt_write_probe");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return AppDomain.CurrentDomain.BaseDirectory;
        }
        catch
        {
            Directory.CreateDirectory(save);
            return save;
        }
    }

    string ActiveConfigPath()
    {
        return Path.Combine(WritableBaseDir(), "trainer_config.ini");
    }

    void LoadConfig(string gameDirArg)
    {
        if (!string.IsNullOrEmpty(gameDirArg))
        {
            autoDetectDir = false;
            gameDir = NormalizeDir(gameDirArg);
            SaveConfig();
            return;
        }
        string[] paths = { configPath, Path.Combine(save, "trainer_config.ini") };
        foreach (string p in paths)
        {
            if (!File.Exists(p)) continue;
            try
            {
                var cfg = Parse(p);
                string m;
                if (cfg.TryGetValue("mode", out m))
                    autoDetectDir = !string.Equals(m.Trim(), "manual", StringComparison.OrdinalIgnoreCase);
                string d;
                if (cfg.TryGetValue("game_dir", out d))
                    gameDir = NormalizeDir(d);
                return;
            }
            catch { }
        }
    }

    void SaveConfig()
    {
        try
        {
            string p = ActiveConfigPath();
            string dir = Path.GetDirectoryName(p);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string text = "[config]\nmode=" + (autoDetectDir ? "auto" : "manual") + "\ngame_dir=" + (gameDir ?? "") + "\n";
            File.WriteAllText(p, text, new UTF8Encoding(false));
        }
        catch { }
    }

    void RefreshGameDir(bool showNotice)
    {
        updatingDirUi = true;
        try
        {
            dirMode.SelectedIndex = autoDetectDir ? 0 : 1;
            if (autoDetectDir)
            {
                string detected = DetectGameDir();
                if (!string.IsNullOrEmpty(detected)) gameDir = detected;
                else if (!IsValidGameDir(gameDir)) gameDir = "";
            }
            dirBox.ReadOnly = autoDetectDir;
            dirBox.Text = gameDir;
            detectBtn.Enabled = autoDetectDir && !patching;
        }
        finally
        {
            updatingDirUi = false;
        }
        SaveConfig();
        StartPatchStatusScan();
        if (showNotice)
        {
            if (IsValidGameDir(gameDir)) notice.Text = "已自动检测到游戏目录：" + gameDir;
            else notice.Text = "未自动检测到 DELTARUNE 目录，可切换为“手动指定”并点击“浏览...”选择。";
        }
    }

    void UpdateDirStatus()
    {
        if (IsValidGameDir(gameDir))
        {
            if (totalChapters < 0)
            {
                dirStatus.ForeColor = muted;
                dirStatus.Text = "● 目录有效 · 正在检测补丁状态…";
            }
            else if (totalChapters == 0)
            {
                dirStatus.ForeColor = warn;
                dirStatus.Text = "○ 目录中未找到 chapter*_windows\\data.win";
            }
            else if (patchedChapters >= totalChapters)
            {
                dirStatus.ForeColor = accent;
                dirStatus.Text = "● 目录有效 · 已安装补丁（" + patchedChapters + "/" + totalChapters + " 章）";
            }
            else if (patchedChapters > 0)
            {
                dirStatus.ForeColor = warn;
                dirStatus.Text = "● 目录有效 · 部分已打补丁（" + patchedChapters + "/" + totalChapters + " 章），可点“安装补丁”补齐";
            }
            else
            {
                dirStatus.ForeColor = warn;
                dirStatus.Text = "● 目录有效 · 未安装补丁（0/" + totalChapters + " 章），请先点“安装补丁”";
            }
        }
        else if (string.IsNullOrEmpty(gameDir))
        {
            dirStatus.ForeColor = warn;
            dirStatus.Text = autoDetectDir ? "○ 未自动检测到目录，可切换手动指定或点击浏览" : "○ 请点击“浏览...”或输入 DELTARUNE 游戏目录";
        }
        else
        {
            dirStatus.ForeColor = warn;
            dirStatus.Text = "○ 目录中未找到 DELTARUNE.exe 或章节文件";
        }
    }

    void OnDirModeChanged()
    {
        if (updatingDirUi) return;
        autoDetectDir = dirMode.SelectedIndex == 0;
        RefreshGameDir(autoDetectDir);
        if (!autoDetectDir) notice.Text = "已切换为手动指定游戏目录，可直接输入路径或点击“浏览...”。";
    }

    void ApplyManualDirInput()
    {
        if (updatingDirUi) return;
        gameDir = NormalizeDir(dirBox.Text);
        dirBox.Text = gameDir;
        SaveConfig();
        StartPatchStatusScan();
        if (IsValidGameDir(gameDir)) notice.Text = "已更新游戏目录：" + gameDir;
        else if (!string.IsNullOrEmpty(gameDir)) notice.Text = "提示：所选目录中未检测到 DELTARUNE.exe 或章节 data.win，请确认路径。";
    }

    void BrowseGameDir()
    {
        using (var dlg = new FolderBrowserDialog())
        {
            dlg.Description = "选择 DELTARUNE 游戏根目录（包含 DELTARUNE.exe 或 chapter1_windows）";
            dlg.ShowNewFolderButton = false;
            if (!string.IsNullOrEmpty(gameDir) && Directory.Exists(gameDir)) dlg.SelectedPath = gameDir;
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            autoDetectDir = false;
            gameDir = NormalizeDir(dlg.SelectedPath);
            updatingDirUi = true;
            dirMode.SelectedIndex = 1;
            dirBox.ReadOnly = false;
            dirBox.Text = gameDir;
            detectBtn.Enabled = false;
            updatingDirUi = false;
            SaveConfig();
            StartPatchStatusScan();
            if (IsValidGameDir(gameDir)) notice.Text = "已手动设置游戏目录：" + gameDir;
            else notice.Text = "已设置目录，但未在其中找到 DELTARUNE.exe 或章节文件，请确认路径是否正确。";
        }
    }

    string FindUndertaleModCli()
    {
        string baseDir = AppDomain.CurrentDomain.BaseDirectory;
        string[] candidates = {
            Path.Combine(baseDir, @"tools\UndertaleModCli\UndertaleModCli.exe"),
            Path.Combine(baseDir, @"UndertaleModCli\UndertaleModCli.exe"),
            Path.Combine(baseDir, "UndertaleModCli.exe"),
            Path.Combine(save, @"tools\UndertaleModCli\UndertaleModCli.exe")
        };
        foreach (string c in candidates)
        {
            if (File.Exists(c)) return c;
        }
        try
        {
            string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string part in pathEnv.Split(';'))
            {
                if (string.IsNullOrWhiteSpace(part)) continue;
                string c = Path.Combine(part.Trim(), "UndertaleModCli.exe");
                if (File.Exists(c)) return c;
            }
        }
        catch { }
        return null;
    }

    void SetPatchingUi(bool busy)
    {
        patching = busy;
        installBtn.Enabled = !busy;
        restoreBtn.Enabled = !busy;
        browseBtn.Enabled = !busy;
        dirMode.Enabled = !busy;
        dirBox.Enabled = !busy;
        detectBtn.Enabled = !busy && autoDetectDir;
        installBtn.Text = busy ? "安装中…" : "安装补丁";
    }

    void UiNotice(string text)
    {
        if (closing || IsDisposed) return;
        try { BeginInvoke((Action)delegate { if (!closing) notice.Text = text; }); }
        catch { }
    }

    void InstallPatch()
    {
        if (patching) return;
        foreach (var p in Process.GetProcessesByName("DELTARUNE"))
        {
            if (!p.HasExited) { MessageBox.Show("请先完全退出游戏，再安装补丁。", Text); return; }
        }
        if (autoDetectDir && !IsValidGameDir(gameDir)) RefreshGameDir(false);
        string root = NormalizeDir(gameDir);
        if (!IsValidGameDir(root))
        {
            MessageBox.Show("请先选择有效的 DELTARUNE 游戏根目录（包含 chapter1_windows\\data.win 等文件）。", Text);
            return;
        }

        var toPatch = new List<int>();
        int existing = 0;
        for (int ch = 1; ch <= 5; ch++)
        {
            string f = Path.Combine(root, "chapter" + ch + "_windows\\data.win");
            if (!File.Exists(f)) continue;
            existing++;
            if (!FileContainsAscii(f, PatchMarkerBytes)) toPatch.Add(ch);
        }
        if (existing == 0)
        {
            MessageBox.Show("所选目录中未找到任何 chapter*_windows\\data.win 文件。", Text);
            return;
        }
        if (toPatch.Count == 0)
        {
            MessageBox.Show("当前游戏目录的全部 " + existing + " 个章节均已安装修改器补丁，无需重复安装。\n请直接启动游戏并进入章节即可连接。", Text);
            return;
        }

        string cliPath = FindUndertaleModCli();
        bool needDownload = false;
        if (string.IsNullOrEmpty(cliPath))
        {
            DialogResult choice = MessageBox.Show(
                "未找到补丁编译工具 UndertaleModCli.exe。\n\n" +
                "• 点击【是】：自动从 GitHub 官方发布页下载 UndertaleModCli v0.9.2.0（约 60 MB，仅首次需要）并自动完成打补丁。\n" +
                "• 点击【否】：手动选择本机已有的 UndertaleModCli.exe。\n" +
                "• 点击【取消】：退出安装。",
                Text, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (choice == DialogResult.Cancel) return;
            if (choice == DialogResult.Yes)
            {
                needDownload = true;
            }
            else
            {
                using (var ofd = new OpenFileDialog())
                {
                    ofd.Title = "选择 UndertaleModCli.exe";
                    ofd.Filter = "UndertaleModCli.exe|UndertaleModCli.exe|可执行文件|*.exe";
                    if (ofd.ShowDialog(this) != DialogResult.OK) return;
                    cliPath = ofd.FileName;
                }
            }
        }

        string chList = string.Join("、", toPatch.ConvertAll<string>(delegate(int c) { return "第" + c + "章"; }).ToArray());
        if (MessageBox.Show(
            "即将为以下目录安装修改器控制补丁：\n" + root + "\n\n待处理章节：" + chList +
            "\n\n安装前会自动备份原文件，不修改游戏存档，保留当前汉化/模组。是否继续？",
            Text, MessageBoxButtons.YesNo, MessageBoxIcon.Information) != DialogResult.Yes) return;

        SetPatchingUi(true);
        notice.Text = needDownload ? "准备下载 UndertaleModCli v0.9.2.0…" : "正在准备备份并安装补丁…";

        ThreadPool.QueueUserWorkItem(delegate
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "cdt_patch_" + Guid.NewGuid().ToString("N"));
            string backupName = "codex_trainer_backup_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string backupRoot = Path.Combine(root, backupName);
            var replaced = new List<string[]>();
            try
            {
                Directory.CreateDirectory(tempDir);
                if (needDownload)
                {
                    string toolsDir = Path.Combine(WritableBaseDir(), @"tools\UndertaleModCli");
                    cliPath = DownloadUtmtCli(toolsDir, tempDir);
                }

                string gmlPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "trainer_step.gml");
                if (!File.Exists(gmlPath))
                {
                    gmlPath = Path.Combine(tempDir, "trainer_step.gml");
                    File.WriteAllText(gmlPath, EmbeddedTrainerStepGml, new UTF8Encoding(false));
                }
                string csxPath = Path.Combine(tempDir, "patch.csx");
                File.WriteAllText(csxPath, EmbeddedPatchCsx, new UTF8Encoding(false));

                Directory.CreateDirectory(backupRoot);
                var manifestLines = new List<string>();
                for (int idx = 0; idx < toPatch.Count; idx++)
                {
                    int ch = toPatch[idx];
                    string rel = "chapter" + ch + "_windows\\data.win";
                    string orig = Path.Combine(root, rel);
                    string bakFileName = "chapter" + ch + ".win";
                    string bakPath = Path.Combine(backupRoot, bakFileName);
                    string outPath = Path.Combine(tempDir, "patched_ch" + ch + ".win");

                    UiNotice("[" + (idx + 1) + "/" + toPatch.Count + "] 正在备份第 " + ch + " 章原文件…");
                    string origHash = Hash(orig);
                    File.Copy(orig, bakPath, true);
                    if (Hash(bakPath) != origHash) throw new IOException("第 " + ch + " 章原文件备份校验失败。");

                    UiNotice("[" + (idx + 1) + "/" + toPatch.Count + "] 正在编译第 " + ch + " 章补丁（可能需要几十秒，请耐心等待）…");
                    RunUtmtCli(cliPath, orig, csxPath, outPath, gmlPath, ch);

                    if (!File.Exists(outPath) || new FileInfo(outPath).Length < 1000000)
                        throw new IOException("第 " + ch + " 章补丁输出文件异常。");
                    if (!FileContainsAscii(outPath, PatchMarkerBytes))
                        throw new IOException("第 " + ch + " 章补丁校验失败（未检测到控制桥接代码）。");
                    string patchHash = Hash(outPath);

                    if (Hash(orig) != origHash) throw new IOException("安装期间第 " + ch + " 章原文件被外部修改，已中止。");
                    string tmpInstall = orig + ".cdt-install";
                    File.Copy(outPath, tmpInstall, true);
                    File.Replace(tmpInstall, orig, null);
                    replaced.Add(new string[] { bakPath, orig });
                    if (Hash(orig) != patchHash) throw new IOException("第 " + ch + " 章写入校验失败。");

                    manifestLines.Add(rel + "\t" + backupName + "\\" + bakFileName + "\t" + origHash + "\t" + patchHash);
                }

                string backupManifest = Path.Combine(backupRoot, "installed.tsv");
                File.WriteAllLines(backupManifest, manifestLines.ToArray(), new UTF8Encoding(false));
                try
                {
                    string localManifest = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "installed.tsv");
                    File.WriteAllLines(localManifest, manifestLines.ToArray(), new UTF8Encoding(false));
                }
                catch { }

                if (!closing && !IsDisposed)
                {
                    BeginInvoke((Action)delegate
                    {
                        SetPatchingUi(false);
                        StartPatchStatusScan();
                        notice.Text = "补丁安装完成！备份保存在 " + backupName + "。现在可以启动游戏并进入章节。";
                        MessageBox.Show("补丁安装完成！（共 " + toPatch.Count + " 章）\n\n原文件已备份至：\n" + backupRoot + "\n\n现在可以点击“启动游戏”并进入具体章节，修改器会自动连接。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    });
                }
            }
            catch (Exception ex)
            {
                foreach (string[] pair in replaced)
                {
                    try { File.Copy(pair[0], pair[1], true); } catch { }
                }
                if (!closing && !IsDisposed)
                {
                    BeginInvoke((Action)delegate
                    {
                        SetPatchingUi(false);
                        StartPatchStatusScan();
                        notice.Text = "补丁安装失败：" + ex.Message;
                        MessageBox.Show("补丁安装失败（已自动回滚）：\n\n" + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                    });
                }
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            }
        });
    }

    string DownloadUtmtCli(string toolsDir, string tempDir)
    {
        ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | SecurityProtocolType.Tls12;
        string zipPath = Path.Combine(tempDir, "utmt_cli.zip");
        using (var wc = new WebClient())
        {
            wc.Headers.Add("User-Agent", "DeltaruneLocalTrainer/1.2");
            int lastPct = -1;
            wc.DownloadProgressChanged += delegate(object s, DownloadProgressChangedEventArgs e)
            {
                if (e.ProgressPercentage != lastPct)
                {
                    lastPct = e.ProgressPercentage;
                    UiNotice("正在下载 UndertaleModCli v0.9.2.0… " + lastPct + "%");
                }
            };
            var done = new ManualResetEvent(false);
            Exception dlErr = null;
            wc.DownloadFileCompleted += delegate(object s, System.ComponentModel.AsyncCompletedEventArgs e)
            {
                dlErr = e.Error;
                done.Set();
            };
            wc.DownloadFileAsync(new Uri(UtmtDownloadUrl), zipPath);
            done.WaitOne();
            if (dlErr != null) throw new IOException("下载 UndertaleModCli 失败（可检查网络或手动下载后选择）：" + dlErr.Message, dlErr);
        }
        UiNotice("下载完成，正在解压 UndertaleModCli…");
        if (Directory.Exists(toolsDir)) Directory.Delete(toolsDir, true);
        Directory.CreateDirectory(toolsDir);
        ZipFile.ExtractToDirectory(zipPath, toolsDir);
        string exe = Path.Combine(toolsDir, "UndertaleModCli.exe");
        if (File.Exists(exe)) return exe;
        string[] found = Directory.GetFiles(toolsDir, "UndertaleModCli.exe", SearchOption.AllDirectories);
        if (found.Length > 0) return found[0];
        throw new IOException("解压后未找到 UndertaleModCli.exe。");
    }

    static void RunUtmtCli(string cliPath, string inputWin, string csxPath, string outputWin, string gmlPath, int ch)
    {
        var psi = new ProcessStartInfo
        {
            FileName = cliPath,
            Arguments = "load \"" + inputWin + "\" -s \"" + csxPath + "\" -o \"" + outputWin + "\" -f",
            WorkingDirectory = Path.GetDirectoryName(cliPath),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        psi.EnvironmentVariables["DOTNET_SYSTEM_GLOBALIZATION_INVARIANT"] = "1";
        psi.EnvironmentVariables["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        psi.EnvironmentVariables["CDT_GML_PATH"] = gmlPath;
        psi.EnvironmentVariables["CDT_CHAPTER"] = ch.ToString(CultureInfo.InvariantCulture);

        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        using (var proc = new Process { StartInfo = psi })
        {
            proc.OutputDataReceived += delegate(object s, DataReceivedEventArgs e) { if (e.Data != null) stdout.AppendLine(e.Data); };
            proc.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e) { if (e.Data != null) stderr.AppendLine(e.Data); };
            proc.Start();
            try { proc.StandardInput.Close(); } catch { }
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            if (!proc.WaitForExit(300000))
            {
                try { proc.Kill(); } catch { }
                throw new TimeoutException("第 " + ch + " 章补丁编译超时。");
            }
            if (proc.ExitCode != 0)
            {
                string detail = (stderr.ToString() + "\n" + stdout.ToString()).Trim();
                if (detail.Length > 500) detail = detail.Substring(detail.Length - 500);
                throw new IOException("UndertaleModCli 编译第 " + ch + " 章失败（退出码 " + proc.ExitCode + "）：\n" + detail);
            }
        }
    }

    static Dictionary<string,string> Parse(string path)
    {
        var d=new Dictionary<string,string>();
        using(var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
        using(var r=new StreamReader(f)) { string line;while((line=r.ReadLine())!=null){int n=line.IndexOf('=');if(n>0)d[line.Substring(0,n)]=line.Substring(n+1);} }
        return d;
    }
    string Get(string key,string fallback="—") { string s; return status.TryGetValue(key,out s)?s:fallback; }
    void Poll()
    {
        try
        {
            Directory.CreateDirectory(save);
            FileInfo newest=null;
            foreach(string f in Directory.GetFiles(save,"codex_trainer_status_*.txt")){var fi=new FileInfo(f);if(newest==null||fi.LastWriteTimeUtc>newest.LastWriteTimeUtc)newest=fi;}
            bool connected=newest!=null&&(DateTime.UtcNow-newest.LastWriteTimeUtc).TotalSeconds<3;
            if(connected)
            {
                if(autoDetectDir && !IsValidGameDir(gameDir)) RefreshGameDir(false);
                var next=Parse(newest.FullName);
                if(!next.ContainsKey("complete")){WriteControl(false);return;}
                status=next;
                int nextChapter;int.TryParse(Get("chapter","0"),out nextChapter);
                if(chapter!=nextChapter){chapter=nextChapter;op=0;seq++;}
                ready=Get("ready")=="1";battle=Get("battle")=="1";
                state.ForeColor = accent;
                state.Text="● 已连接第 "+chapter+" 章  ·  "+(ready?(battle?"战斗中":"探索中"):"请进入可操作场景");
                string team="";string[] names={"", "Kris", "Susie", "Ralsei", "Noelle"};
                for(int i=0;i<3;i++) { string p=Get("party"+i,"");if(p.Length==0)continue;string[] a=p.Split(',');int id;if(a.Length==4&&int.TryParse(a[0],out id))team+=(id<names.Length?names[id]:"角色"+id)+"  "+a[1]+" / "+a[2]+" HP · 防御 "+a[3]+"    "; }
                live.Text="金钱  "+Get("gold")+"     TP  "+Get("tp")+"%\n"+team+"\n"+Get("room","");
                if(op!=0 && Get("ack")==seq.ToString(CultureInfo.InvariantCulture)){op=0;notice.Text="已生效；上方显示游戏回读的实际数值。";}
                else if(op!=0 && (DateTime.UtcNow-sent).TotalSeconds>4){op=0;seq++;notice.Text="本次修改未收到确认，已取消。请返回游戏后重试。";}
            }
            else
            {
                ready=false;battle=false;op=0;
                if (IsValidGameDir(gameDir) && totalChapters > 0 && patchedChapters == 0)
                {
                    state.ForeColor = warn;
                    state.Text = "○ 当前游戏尚未安装补丁 · 请先点击下方“安装补丁”";
                    live.Text = "检测到游戏目录但尚未打入控制补丁。请先关闭游戏并点击“安装补丁”，再启动游戏进入章节。";
                }
                else
                {
                    state.ForeColor = accent;
                    state.Text="○ 等待游戏连接 · 请启动游戏并进入章节";
                    live.Text="支持第 1～5 章。进入具体章节读档后自动连接；游戏暂停或失去响应时回读也会暂停。";
                }
            }
            foreach(var b in actions)b.Enabled=ready;
            actions[5].Enabled=ready&&battle;
            WriteControl(false);
        }
        catch(Exception e){ready=false;state.Text="连接暂不可用";notice.Text=e.Message;foreach(var b in actions)b.Enabled=false;}
    }
    void Command(int code,decimal value)
    {
        if(!ready || (code==5&&!battle)) {notice.Text="请先进入对应的游戏场景。";return;}
        if(op!=0){notice.Text="上一条修改正在等待游戏确认。";return;}
        op=code;val=value;target=code==6?0:party.SelectedIndex;seq++;sent=DateTime.UtcNow;
        if(code==1&&hpLock.Checked)notice.Text="锁血开启时生命会立即回满；要设置当前生命，请先关闭锁血。";
        else notice.Text="正在等待游戏确认…";
        WriteControl(false);
    }
    void WriteControl(bool off)
    {
        try
        {
            if(closing&&!off)return;
            Directory.CreateDirectory(save);
            string text="[control]\nheartbeat="+DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()+"\nenabled="+(off?0:1)+"\nlockhp="+(!off&&hpLock.Checked?1:0)+"\ngod="+(!off&&god.Checked?1:0)+"\nlocktp="+(!off&&tpLock.Checked?1:0)+"\ntp="+tp.Value.ToString(CultureInfo.InvariantCulture)+"\nseq="+seq+"\nop="+(off?0:op)+"\nvalue="+val.ToString(CultureInfo.InvariantCulture)+"\ntarget="+target+"\n";
            string path=Path.Combine(save,"codex_trainer_control.ini"),tmp=path+".tmp";
            File.WriteAllText(tmp,text,new UTF8Encoding(false));
            if(File.Exists(path))File.Replace(tmp,path,null);else File.Move(tmp,path);
        }
        catch(Exception e){notice.Text="控制文件写入失败："+e.Message;}
    }
    void Disable(){hpLock.Checked=false;god.Checked=false;tpLock.Checked=false;op=0;seq++;WriteControl(false);notice.Text="持续效果已关闭。已修改的数值不会自动恢复，可重新读档撤销未保存的修改。";}
    void Launch()
    {
        string exe = string.IsNullOrEmpty(gameDir) ? "" : Path.Combine(gameDir, "DELTARUNE.exe");
        bool isSteamPath = !string.IsNullOrEmpty(gameDir) && gameDir.IndexOf("steamapps", StringComparison.OrdinalIgnoreCase) >= 0;
        if (!autoDetectDir && !isSteamPath && File.Exists(exe))
        {
            Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = gameDir, UseShellExecute = true });
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo("steam://rungameid/1671210") { UseShellExecute = true });
        }
        catch
        {
            if (File.Exists(exe)) Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = gameDir, UseShellExecute = true });
            else throw;
        }
    }
    static string Hash(string file){using(var s=File.OpenRead(file))using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(s)).Replace("-","");}
    string FindManifest(string rootDir)
    {
        string newest = null;
        DateTime newestTime = DateTime.MinValue;
        try
        {
            foreach (string dir in Directory.GetDirectories(rootDir, "codex_trainer_backup_*"))
            {
                string candidate = Path.Combine(dir, "installed.tsv");
                if (File.Exists(candidate))
                {
                    DateTime t = File.GetLastWriteTimeUtc(candidate);
                    if (t > newestTime) { newestTime = t; newest = candidate; }
                }
            }
        }
        catch { }
        if (newest != null) return newest;
        return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "installed.tsv");
    }
    void Restore()
    {
        if (patching) return;
        foreach(var p in Process.GetProcessesByName("DELTARUNE")) { if(!p.HasExited){MessageBox.Show("请先退出游戏，再恢复文件。",Text);return;} }
        if (autoDetectDir && !IsValidGameDir(gameDir)) RefreshGameDir(false);
        string root = NormalizeDir(gameDir);
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) throw new IOException("未设置有效的游戏目录，请先自动检测或手动选择 DELTARUNE 游戏目录。");
        string manifest = FindManifest(root);
        if(!File.Exists(manifest))throw new IOException("未找到安装记录（installed.tsv），无法自动恢复。");
        var lines=File.ReadAllLines(manifest);
        foreach(string line in lines)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            string[] a=line.Split('\t');if(a.Length!=4)throw new IOException("安装记录格式错误。");
            string current=Path.GetFullPath(Path.Combine(root,a[0])),backup=Path.GetFullPath(Path.Combine(root,a[1]));
            if(!current.StartsWith(root+"\\",StringComparison.OrdinalIgnoreCase)||!backup.StartsWith(root+"\\",StringComparison.OrdinalIgnoreCase))throw new IOException("安装路径校验失败。");
            if(!File.Exists(backup))throw new IOException("未找到备份文件：" + backup);
            if(Hash(backup)!=a[2])throw new IOException("原文件备份校验失败，已停止恢复。");
            string hash=Hash(current);if(hash!=a[3]&&hash!=a[2])throw new IOException("游戏文件已被更新或再次打补丁，自动恢复已停止，以免覆盖新版。");
        }
        if(MessageBox.Show("确定恢复以下目录中安装修改器前的章节文件（保留当时的汉化）？存档不受影响。\n\n" + root,Text,MessageBoxButtons.YesNo)!=DialogResult.Yes)return;
        Disable();
        foreach(string line in lines)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var a=line.Split('\t');string dst=Path.Combine(root,a[0]),tmp=dst+".cdt-restore";File.Copy(Path.Combine(root,a[1]),tmp,true);File.Replace(tmp,dst,null);
        }
        StartPatchStatusScan();
        notice.Text="原游戏文件已恢复。要再次使用需重新点击“安装补丁”。";
    }

    const string EmbeddedPatchCsx = @"using System;
using System.IO;
using System.Linq;
using UndertaleModLib.Decompiler;
using UndertaleModLib.Compiler;
EnsureDataLoaded();
string gmlPath = Environment.GetEnvironmentVariable(""CDT_GML_PATH"");
string chEnv = Environment.GetEnvironmentVariable(""CDT_CHAPTER"");
int chapter = !string.IsNullOrWhiteSpace(chEnv)
    ? int.Parse(chEnv.Trim())
    : int.Parse(Path.GetFileName(Path.GetDirectoryName(FilePath)).Substring(7, 1));
if (string.IsNullOrWhiteSpace(gmlPath)) throw new Exception(""Missing CDT_GML_PATH"");
var context = new GlobalDecompileContext(Data);
string GML(UndertaleCode c) => new Underanalyzer.Decompiler.DecompileContext(context, c, Data.ToolInfo.DecompilerSettings).DecompileToString();
CodeImportGroup group = new(Data) { MainThreadAction = MainThreadAction };
var time = Data.Code.ByName(""gml_Object_obj_time_Step_1"");
if (time == null || GML(time).Contains(""cdt_poll"")) throw new Exception(""Missing time event or already patched"");
group.QueueAppend(time, File.ReadAllText(gmlPath).Replace(""CHAPTER"", chapter.ToString()));
string[] names = { ""scr_damage"", ""scr_damage_all"", ""scr_damage_all_overworld"", ""scr_damage_proportional"", ""scr_damage_sneo_final_attack"" };
foreach (string name in names)
{
    var c = Data.Code.ByName(""gml_GlobalScript_"" + name);
    if (c == null) continue;
    string src = GML(c);
    if (src.Contains(""cdt_god"")) continue;
    string guard = ""\n    if (variable_global_exists(\""cdt_god\"") && (global.cdt_god || global.cdt_lockhp)) return;\n"";
    int at = src.IndexOf('{');
    if (at < 0 || !src.StartsWith(""function "" + name + ""("")) throw new Exception(""Unexpected damage script: "" + name);
    group.QueueReplace(c, src.Insert(at + 1, guard));
}
group.Import();
";

    const string EmbeddedTrainerStepGml = @"// DELTARUNE Local Trainer bridge v1. No network, no automatic saving.
if (!variable_instance_exists(id, ""cdt_poll""))
{
    cdt_poll = -1000;
    cdt_beat = -1;
    cdt_seen = -10000;
    cdt_ack = -1;
    cdt_enabled = 0;
    cdt_lockhp = 0;
    cdt_god = 0;
    cdt_locktp = 0;
    cdt_tp = 100;
    cdt_seq = -1;
    cdt_op = 0;
    cdt_value = 0;
    cdt_target = 0;
    cdt_initialized = false;
    global.cdt_active = false;
    global.cdt_god = false;
    global.cdt_lockhp = false;
}
var _cdt_pollnow = current_time - cdt_poll >= 200;
if (_cdt_pollnow)
{
    cdt_poll = current_time;
    if (file_exists(""codex_trainer_control.ini""))
    {
        ini_open(""codex_trainer_control.ini"");
        var _cdt_beat = ini_read_real(""control"", ""heartbeat"", -1);
        if (_cdt_beat != cdt_beat)
        {
            cdt_beat = _cdt_beat;
            cdt_seen = current_time;
        }
        cdt_enabled = ini_read_real(""control"", ""enabled"", 0);
        cdt_lockhp = ini_read_real(""control"", ""lockhp"", 0);
        cdt_god = ini_read_real(""control"", ""god"", 0);
        cdt_locktp = ini_read_real(""control"", ""locktp"", 0);
        cdt_tp = clamp(ini_read_real(""control"", ""tp"", 100), 0, 100);
        cdt_seq = ini_read_real(""control"", ""seq"", -1);
        cdt_op = ini_read_real(""control"", ""op"", 0);
        cdt_value = ini_read_real(""control"", ""value"", 0);
        cdt_target = ini_read_real(""control"", ""target"", 0);
        ini_close();
        if (!cdt_initialized) { cdt_ack = cdt_seq; cdt_initialized = true; }
    }
    else cdt_enabled = 0;
}
global.cdt_active = cdt_enabled == 1 && current_time - cdt_seen < 3500;
global.cdt_god = global.cdt_active && cdt_god == 1;
global.cdt_lockhp = global.cdt_active && cdt_lockhp == 1;
var _cdt_ready = variable_global_exists(""hp"") && variable_global_exists(""maxhp"") && variable_global_exists(""char"") && (instance_exists(obj_mainchara) || instance_exists(obj_battlecontroller));
var _cdt_battle = instance_exists(obj_battlecontroller);
if (_cdt_ready && global.cdt_active)
{
    if (cdt_seq != cdt_ack && cdt_op != 0)
    {
        var _cdt_apply = cdt_op != 5 || _cdt_battle;
        if (_cdt_apply)
        {
            for (var _cdt_i = 0; _cdt_i < array_length(global.char); _cdt_i++)
            {
                var _cdt_c = global.char[_cdt_i];
                if (_cdt_c > 0 && _cdt_c < array_length(global.hp) && (cdt_target == 0 || cdt_target == _cdt_c))
                {
                    if (cdt_op == 1) global.hp[_cdt_c] = clamp(round(cdt_value), 1, global.maxhp[_cdt_c]);
                    if (cdt_op == 2)
                    {
                        global.maxhp[_cdt_c] = clamp(round(cdt_value), 1, 99999);
                        global.hp[_cdt_c] = global.maxhp[_cdt_c];
                    }
                    if (cdt_op == 3)
                    {
                        var _cdt_df = clamp(round(cdt_value), 0, 9999);
                        var _cdt_old = global.df[_cdt_c];
                        global.df[_cdt_c] = _cdt_df;
                        if (_cdt_battle && _cdt_i < 3) global.battledf[_cdt_i] += _cdt_df - _cdt_old;
                    }
                    if (cdt_op == 6) global.hp[_cdt_c] = global.maxhp[_cdt_c];
                }
            }
            if (cdt_op == 4) global.gold = clamp(round(cdt_value), 0, 9999999);
            if (cdt_op == 5) global.tension = global.maxtension * clamp(cdt_value, 0, 100) / 100;
            cdt_ack = cdt_seq;
        }
    }
    if (cdt_lockhp == 1)
    {
        for (var _cdt_i = 0; _cdt_i < array_length(global.char); _cdt_i++)
        {
            var _cdt_c = global.char[_cdt_i];
            if (_cdt_c > 0 && _cdt_c < array_length(global.hp)) global.hp[_cdt_c] = global.maxhp[_cdt_c];
        }
    }
    if (cdt_locktp == 1 && _cdt_battle) global.tension = global.maxtension * cdt_tp / 100;
}
if (_cdt_pollnow)
{
    var _cdt_f = file_text_open_write(""codex_trainer_status_CHAPTER.txt"");
    file_text_write_string(_cdt_f, ""chapter=CHAPTER\nready="" + string(_cdt_ready) + ""\nbattle="" + string(_cdt_battle) + ""\nroom="" + room_get_name(room) + ""\nack="" + string(cdt_ack) + ""\nactive="" + string(global.cdt_active) + ""\ngod="" + string(global.cdt_god) + ""\nlockhp="" + string(cdt_lockhp) + ""\nlocktp="" + string(cdt_locktp) + ""\nsavepath="" + working_directory + ""\n"");
    if (_cdt_ready)
    {
        file_text_write_string(_cdt_f, ""gold="" + string(global.gold) + ""\ntp="" + string(global.tension / max(1,global.maxtension) * 100) + ""\n"");
        for (var _cdt_i = 0; _cdt_i < array_length(global.char); _cdt_i++)
        {
            var _cdt_c = global.char[_cdt_i];
            if (_cdt_c > 0 && _cdt_c < array_length(global.hp))
            {
                file_text_write_string(_cdt_f, ""party"" + string(_cdt_i) + ""="" + string(_cdt_c) + "","" + string(global.hp[_cdt_c]) + "","" + string(global.maxhp[_cdt_c]) + "","" + string(global.df[_cdt_c]) + ""\n"");
            }
        }
    }
    file_text_write_string(_cdt_f,""complete=1\n"");
    file_text_close(_cdt_f);
}
";
}
