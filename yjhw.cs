// 一键回窝 —— 给人类用的一键救命按钮。
// 做什么：把被搬走的程序目录搬回原位，把程序拉起来，留一份尸检报告。
// 不做什么：不上传文件、不删原目录、不替你决定。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Management;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

// ---------------- 本地配置 ----------------
public static class Store
{
    public static string Dir
    {
        get
        {
            string d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "急救助手");
            if (!Directory.Exists(d)) Directory.CreateDirectory(d);
            return d;
        }
    }
    public static string File_ { get { return Path.Combine(Dir, "config.json"); } }

    public static Dictionary<string, object> Load()
    {
        try
        {
            var js = new JavaScriptSerializer();
            return js.Deserialize<Dictionary<string, object>>(System.IO.File.ReadAllText(File_, Encoding.UTF8));
        }
        catch { return new Dictionary<string, object>(); }
    }

    public static void Save(Dictionary<string, object> d)
    {
        try
        {
            var js = new JavaScriptSerializer();
            System.IO.File.WriteAllText(File_, js.Serialize(d), new UTF8Encoding(false));
        }
        catch { }
    }

    public static string Get(Dictionary<string, object> d, string k)
    {
        object v;
        return d.TryGetValue(k, out v) && v != null ? Convert.ToString(v) : "";
    }

    public static List<string> GetList(Dictionary<string, object> d, string k)
    {
        var outl = new List<string>();
        object v;
        if (!d.TryGetValue(k, out v) || v == null) return outl;
        var arr = v as object[];
        if (arr == null) return outl;
        foreach (var o in arr) if (o != null) outl.Add(Convert.ToString(o));
        return outl;
    }
}

// ---------------- 找 + 搬 ----------------
public static class Local
{
    static readonly string[] SkipDirs = { "windows", "program files", "program files (x86)", "$recycle.bin",
                                          "system volume information", "perflogs", "recovery", "windows.old",
                                          "programdata", "appdata" };

    public static List<KeyValuePair<string, string>> ScanWiped(string root, int depth, List<string> log)
    {
        var found = new List<KeyValuePair<string, string>>();
        if (!Directory.Exists(root)) return found;
        try
        {
            foreach (var d in Directory.GetDirectories(root))
            {
                string name = Path.GetFileName(d);
                string low = name.ToLowerInvariant();
                bool skip = false;
                foreach (var s in SkipDirs) if (low == s) skip = true;
                if (skip) { continue; }

                int i = name.IndexOf("-wiped-", StringComparison.OrdinalIgnoreCase);
                if (i <= 0) i = name.IndexOf("_broken_", StringComparison.OrdinalIgnoreCase);
                if (i > 0)
                {
                    string orig = Path.Combine(Path.GetDirectoryName(d), name.Substring(0, i));
                    found.Add(new KeyValuePair<string, string>(d, orig));
                    log.Add("发现被搬走的目录：" + d);
                    log.Add("  原位应为：" + orig);
                    continue;
                }
                if (depth > 1) found.AddRange(ScanWiped(d, depth - 1, log));
            }
        }
        catch (Exception) { }
        return found;
    }

    public static List<KeyValuePair<string, string>> ScanAll(List<string> log)
    {
        var items = ScanWiped(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), 3, log);
        try
        {
            foreach (var dr in DriveInfo.GetDrives())
            {
                if (dr.DriveType != DriveType.Fixed) continue;
                items.AddRange(ScanWiped(dr.RootDirectory.FullName, 2, log));
            }
        }
        catch (Exception) { }
        var seen = new Dictionary<string, bool>();
        var uniq = new List<string>();
        foreach (var l in log)
        {
            string k = l.Trim();
            if (seen.ContainsKey(k)) continue;
            seen[k] = true;
            uniq.Add(l);
        }
        log.Clear();
        log.AddRange(uniq);
        return Dedupe(items);
    }

    // 守护目录不见了，按名字在盘上找同名目录
    public static List<string> FindSameName(string name, List<string> log)
    {
        var hits = new List<string>();
        try
        {
            foreach (var dr in DriveInfo.GetDrives())
            {
                if (dr.DriveType != DriveType.Fixed) continue;
                foreach (var hit in Walk(dr.RootDirectory.FullName, 3, name, log))
                    if (!hits.Contains(hit)) hits.Add(hit);
            }
        }
        catch (Exception) { }
        return hits;
    }

    static List<string> Walk(string dir, int depth, string want, List<string> log)
    {
        var hits = new List<string>();
        if (depth <= 0) return hits;
        try
        {
            foreach (var d in Directory.GetDirectories(dir))
            {
                string name = Path.GetFileName(d);
                string low = name.ToLowerInvariant();
                bool skip = false;
                foreach (var s in SkipDirs) if (low == s) skip = true;
                if (skip) continue;
                if (string.Equals(name, want, StringComparison.OrdinalIgnoreCase))
                {
                    hits.Add(d);
                    log.Add("找到同名目录：" + d);
                    continue;
                }
                hits.AddRange(Walk(d, depth - 1, want, log));
            }
        }
        catch (Exception) { }
        return hits;
    }

    public static string PickExe(string dir)
    {
        try
        {
            var exes = Directory.GetFiles(dir, "*.exe", SearchOption.AllDirectories);
            string best = null;
            foreach (var f in exes)
            {
                string n = Path.GetFileName(f).ToLowerInvariant();
                string fl = f.ToLowerInvariant();
                if (n.Contains("unins") || n.Contains("update") || n.Contains("crash")) continue;
                if (fl.Contains("\\dependencies\\") || fl.Contains("node_modules") ||
                    fl.Contains("\\runtime\\") || fl.Contains("crashpad")) continue;
                if (n == "node.exe" || n.Contains("electron")) continue;
                if (best == null) best = f;
            }
            return best;
        }
        catch { return null; }
    }

    public static Process LaunchDetached(string exePath, string workDir, out string err)
    {
        err = null;
        try
        {
            var mc = new ManagementClass("Win32_Process");
            var ip = mc.GetMethodParameters("Create");
            ip["CommandLine"] = "\"" + exePath + "\"";
            ip["CurrentDirectory"] = workDir;
            var op = mc.InvokeMethod("Create", ip, null);
            uint rc = Convert.ToUInt32(op["ReturnValue"]);
            if (rc != 0) { err = "Win32_Process.Create 返回 " + rc; return null; }
            return Process.GetProcessById(Convert.ToInt32(op["ProcessId"]));
        }
        catch (Exception ex) { err = ex.GetType().Name + ": " + ex.Message; return null; }
    }

    public static List<KeyValuePair<string, string>> Dedupe(List<KeyValuePair<string, string>> items)
    {
        var outl = new List<KeyValuePair<string, string>>();
        var seen = new Dictionary<string, bool>();
        foreach (var kv in items)
        {
            string k = kv.Key.ToLowerInvariant() + "|" + kv.Value.ToLowerInvariant();
            if (seen.ContainsKey(k)) continue;
            seen[k] = true;
            outl.Add(kv);
        }
        return outl;
    }

    public static string MoveBack(List<KeyValuePair<string, string>> items, List<string> log, out int restored)
    {
        items = Dedupe(items);
        int done = 0;
        restored = 0;
        foreach (var kv in items)
        {
            string src = kv.Key, dst = kv.Value;
            try
            {
                if (Directory.Exists(dst))
                {
                    bool empty = true;
                    try { empty = Directory.GetFileSystemEntries(dst).Length == 0; } catch { }
                    if (!empty)
                    {
                        string aside = dst + ".before-" + DateTime.Now.ToString("yyyyMMddHHmmss");
                        log.Add("目标已存在，先挪到边上：" + Path.GetFileName(aside));
                        Directory.Move(dst, aside);
                    }
                    else Directory.Delete(dst, true);
                }
                log.Add("搬回：" + Path.GetFileName(src) + " → " + Path.GetFileName(dst));
                Directory.Move(src, dst);
                done++;
            }
            catch (Exception ex)
            {
                log.Add("失败：" + dst + " —— " + ex.Message);
            }
        }
        restored = done;
        if (done == 0) return "没搬回任何东西";
        foreach (var kv in items)
        {
            if (!Directory.Exists(kv.Value)) continue;
            string exePath = PickExe(kv.Value);
            if (exePath == null) continue;
            log.Add("启动：" + exePath);
            string err;
            var p = LaunchDetached(exePath, Path.GetDirectoryName(exePath), out err);
            if (p == null) { log.Add("启动失败：" + err); continue; }
            Thread.Sleep(3000);
            try
            {
                p.Refresh();
                if (!p.HasExited) return "已救回，程序正在运行（pid " + p.Id + "）";
            }
            catch { }
            return "目录已恢复，但程序启动后退出了，请手动打开";
        }
        return "目录已恢复，请双击桌面图标打开";
    }
}

// ---------------- 尸检报告 ----------------
public static class ReportW
{
    public static string Write(string title, List<string> lines, string conclusion)
    {
        try
        {
            string dir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (!Directory.Exists(dir)) dir = Store.Dir;
            string path = Path.Combine(dir, "尸检报告-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".txt");
            var sb = new StringBuilder();
            sb.AppendLine("一键回窝 · 尸检报告");
            sb.AppendLine(new string('=', 46));
            sb.AppendLine("机器：" + Environment.MachineName + " / 用户：" + Environment.UserName);
            sb.AppendLine("系统：" + Environment.OSVersion.VersionString);
            sb.AppendLine("时间：" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine("结论：" + conclusion);
            sb.AppendLine();
            sb.AppendLine("— 它到哪儿去了 —");
            foreach (var l in lines) sb.AppendLine("  " + l);
            sb.AppendLine();
            sb.AppendLine("— 这次做了什么 —");
            sb.AppendLine("  " + title);
            sb.AppendLine();
            sb.AppendLine("（这份报告不上传、不联网，就放在你桌面上。看完可以删。）");
            System.IO.File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
            return path;
        }
        catch (Exception ex) { return "报告写入失败：" + ex.Message; }
    }
}

// ---------------- 界面 ----------------
public class MainForm : Form
{
    readonly Label status = new Label();
    readonly Button go = new Button();
    readonly Button guard = new Button();
    readonly TextBox logBox = new TextBox();

    List<string> log = new List<string>();
    Dictionary<string, object> cfg;

    public MainForm()
    {
        cfg = Store.Load();
        Text = "一键回窝";
        ClientSize = new Size(600, 460);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Microsoft YaHei UI", 9f);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;

        status = new Label { Left = 16, Top = 48, Width = 560, Height = 44, Text = "准备好了，正在自动检查…" };

        go = new Button { Text = "一键回窝", Left = 440, Top = 10, Width = 144, Height = 36 };
        go.Click += (s, e) => Run();

        guard = new Button { Text = "先设一个守护目录", Left = 440, Top = 54, Width = 144, Height = 30 };
        guard.Click += (s, e) => PickGuard();

        logBox = new TextBox { Left = 16, Top = 100, Width = 568, Height = 344,
                               Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
                               BackColor = Color.White, Font = new Font("Consolas", 9f) };

        Controls.Add(status); Controls.Add(go); Controls.Add(guard); Controls.Add(logBox);
        this.Shown += delegate { Run(); };
    }

    void Log(string s)
    {
        log.Add(DateTime.Now.ToString("HH:mm:ss") + "  " + s);
        logBox.Lines = log.ToArray();
        logBox.SelectionStart = logBox.TextLength;
        logBox.ScrollToCaret();
    }

    void PickGuard()
    {
        using (var d = new FolderBrowserDialog())
        {
            d.Description = "选一个你想守着的程序目录（它被搬走时，一键回窝会把它找回来）";
            if (d.ShowDialog() != DialogResult.OK) return;
            var list = Store.GetList(cfg, "guards");
            if (!list.Contains(d.SelectedPath)) list.Add(d.SelectedPath);
            cfg["guards"] = list.ToArray();
            Store.Save(cfg);
            Log("记住了，以后守这个目录：" + d.SelectedPath);
        }
    }

    void Run()
    {
        go.Enabled = false;
        try
        {
            log = new List<string>();
            Log("开始检查…");

            var items = Local.ScanAll(log);

            foreach (var g in Store.GetList(cfg, "guards"))
            {
                if (Directory.Exists(g)) continue;
                Log("守护的目录不见了：" + g);
                string name = Path.GetFileName(g.TrimEnd('\\'));
                foreach (var hit in Local.FindSameName(name, log))
                {
                    var kv = new KeyValuePair<string, string>(hit, g);
                    bool dup = false;
                    foreach (var it in items) if (it.Key == hit) dup = true;
                    if (!dup) items.Add(kv);
                }
            }

            items = Local.Dedupe(items);
            if (items.Count == 0)
            {
                status.Text = "没找到被搬走的程序。";
                Log("没找到。可能是还没被搬走，或者搬走的目录不在常见位置。");
                Log("也可以先点「先设一个守护目录」，把它记下来。");
                return;
            }

            Log("找到 " + items.Count + " 个，开始搬回…");
            int restored = 0;
            string result = Local.MoveBack(items, log, out restored);
            status.Text = result;
            Log(result);

            var lines = new List<string>();
            foreach (var it in items)
                lines.Add(Path.GetFileName(it.Key) + "  →  原位 " + it.Value);
            string rp = ReportW.Write("把 " + items.Count + " 个目录搬回原位", lines, result);
            Log("尸检报告：" + rp);
        }
        catch (Exception ex)
        {
            status.Text = "出错了：" + ex.Message;
            Log("出错了：" + ex);
        }
        finally { go.Enabled = true; }
    }
}

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        bool cli = false;
        foreach (var a in args)
        {
            if (a == "--go" || a == "--cli") cli = true;
        }

        if (cli)
        {
            try { Console.OutputEncoding = new UTF8Encoding(false); } catch { }
            Console.WriteLine("[onekey-huiwo] cli start, no network, no upload");
            var cfg = Store.Load();
            var log = new List<string>();
            var items = Local.ScanAll(log);
            foreach (var g in Store.GetList(cfg, "guards"))
            {
                if (Directory.Exists(g)) continue;
                foreach (var hit in Local.FindSameName(Path.GetFileName(g.TrimEnd('\\')), log))
                {
                    bool dup = false;
                    foreach (var it in items) if (it.Key == hit) dup = true;
                    if (!dup) items.Add(new KeyValuePair<string, string>(hit, g));
                }
            }
            items = Local.Dedupe(items);
            foreach (var l in log) Console.WriteLine(l);
            Console.WriteLine("[onekey-huiwo] found=" + items.Count);
            string res;
            var lines = new List<string>();
            if (items.Count == 0)
            {
                res = "没找到被搬走的目录";
                Console.WriteLine(res);
                lines.Add("（这次什么都没找到，什么都没动）");
            }
            else
            {
                int before = log.Count;
                int restoredCli = 0;
                res = Local.MoveBack(items, log, out restoredCli);
                for (int i = before; i < log.Count; i++) Console.WriteLine(log[i]);
                Console.WriteLine(res);
                foreach (var it in items) lines.Add(Path.GetFileName(it.Key) + "  →  原位 " + it.Value);
            }
            string rp = ReportW.Write("把 " + items.Count + " 个目录搬回原位", lines, res);
            Console.WriteLine("report: " + rp);
            Console.WriteLine("[onekey-huiwo] done, conclusion=" + res);
            return;
        }

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new MainForm());
    }
}
