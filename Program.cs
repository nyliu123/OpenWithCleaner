using Microsoft.Win32;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text;
using System.Text.RegularExpressions;

namespace OpenWithCleaner;

static class Program
{
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new MainWindow());
    }
}

record Location(RegistryHive Hive, RegistryView View, string Path);
record Finding(Location Location, string? ValueName, string Category, string Extension, string Program, string Evidence, bool Removable);
record SavedValue(string Name, RegistryValueKind Kind, string Data);
record SavedKey(string RelativePath, SavedValue[] Values);
record Backup(Location Location, string? ValueName, SavedKey[] Keys);

static class RegistryEngine
{
    const string Classes = @"Software\Classes";
    const string FileExts = @"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts";
    static readonly RegistryHive[] Hives = [RegistryHive.CurrentUser, RegistryHive.LocalMachine];
    static readonly RegistryView[] Views = [RegistryView.Registry64, RegistryView.Registry32];
    public static readonly string BackupDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenWithCleaner", "Backups");
    public static RegistryKey? Open(Location l, bool write = false)
    {
        using var root = RegistryKey.OpenBaseKey(l.Hive, l.View);
        return root.OpenSubKey(l.Path, write);
    }
    static string[] Children(Location l) { using var k = Open(l); return k?.GetSubKeyNames() ?? []; }
    static Location At(Location l, string child) => l with { Path = l.Path + "\\" + child };
    static string? Read(Location l, string name = "") { using var k = Open(l); return k?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string; }
    static string? MissingExecutable(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        var s = Environment.ExpandEnvironmentVariables(command.Trim());
        var m = Regex.Match(s, "^(?:\"([^\"]+\\.exe)\"|([A-Za-z]:\\\\.*?\\.exe)(?=\\s|$))", RegexOptions.IgnoreCase);
        if (!m.Success) return null;
        var path = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
        if (!Regex.IsMatch(path, @"^[A-Za-z]:\\")) return null;
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(path)!);
            if (!drive.IsReady || drive.DriveType != DriveType.Fixed) return null;
            try { File.GetAttributes(path); return null; }
            catch (FileNotFoundException) { return path; }
            catch (DirectoryNotFoundException) { return path; }
        }
        catch { return null; }
    }
    static string? MissingProgId(string id, RegistryView view)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Contains("..")) return null;
        string? evidence = null;
        foreach (var h in Hives)
        {
            var l = new Location(h, view, Classes + "\\" + id + @"\shell\open\command");
            using var k = Open(l);
            if (k == null) continue;
            if (k.GetValue("DelegateExecute") != null) return null;
            var command = k.GetValue("") as string;
            var missing = MissingExecutable(command);
            if (missing == null) return null;
            evidence = missing;
        }
        return evidence;
    }
    static string? MissingApp(string name, RegistryView view) => MissingProgId(@"Applications\" + name, view);
    public static List<Finding> Scan(Action<string> error)
    {
        var result = new List<Finding>();
        void Try(Action a) { try { a(); } catch (Exception e) { error(e.Message); } }
        void Add(Finding f) { if (!result.Contains(f)) result.Add(f); }
        void ScanExtension(Location ext, string extension, bool explorer)
        {
            Try(() => {
                var list = At(ext, "OpenWithList");
                using var k = Open(list);
                if (k != null)
                {
                    if (explorer)
                    {
                        foreach (var n in k.GetValueNames())
                        {
                            if (n.Length != 1 || k.GetValue(n) is not string app) continue;
                            var missing = MissingApp(app, ext.View);
                            if (missing != null) Add(new(list,n,"建议的应用",extension,app,missing,true));
                        }
                    }
                    else foreach (var app in k.GetSubKeyNames())
                    {
                        var missing = MissingApp(app,ext.View);
                        if (missing != null) Add(new(At(list,app),null,"建议的应用",extension,app,missing,true));
                    }
                }
            });
            Try(() => {
                var p = At(ext,"OpenWithProgids");
                using var k = Open(p);
                if (k != null) foreach (var id in k.GetValueNames())
                {
                    var missing = MissingProgId(id,ext.View);
                    if (missing != null) Add(new(p,id,"建议的应用",extension,id,missing,true));
                }
            });
            Try(() => {
                var l = explorer ? At(ext,"UserChoice") : ext;
                var id = Read(l, explorer ? "ProgId" : "");
                if (id == null) return;
                var missing = MissingProgId(id,ext.View);
                if (missing != null) Add(new(l,explorer ? "ProgId" : "","默认应用",extension,id,missing,false));
            });
        }
        foreach (var v in Views)
        {
            foreach (var h in Hives)
            {
                var root = new Location(h,v,Classes);
                Try(() => { foreach (var ext in Children(root).Where(x=>x.StartsWith('.'))) ScanExtension(At(root,ext),ext,false); });
            }
            var explorer = new Location(RegistryHive.CurrentUser,v,FileExts);
            Try(() => { foreach(var ext in Children(explorer).Where(x=>x.StartsWith('.'))) ScanExtension(At(explorer,ext),ext,true); });
            foreach (var h in Hives)
            {
                var apps = new Location(h,v,Classes+@"\Applications");
                Try(() => { foreach(var app in Children(apps)) Try(() => {
                    var missing = MissingApp(app,v);
                    if (missing != null) Add(new(At(apps,app),null,"更多选项","",app,missing,true));
                }); });
            }
        }
        return result;
    }
    static SavedValue SaveValue(RegistryKey key,string name)
    {
        var kind = key.GetValueKind(name);
        var value = key.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames);
        return new(name,kind,JsonSerializer.Serialize(value));
    }
    static void Capture(RegistryKey key,string relative,List<SavedKey> output)
    {
        output.Add(new(relative,key.GetValueNames().Select(n=>SaveValue(key,n)).ToArray()));
        foreach(var n in key.GetSubKeyNames()) { using var child=key.OpenSubKey(n) ?? throw new IOException(n); Capture(child,relative.Length==0?n:relative+"\\"+n,output); }
    }
    public static bool IsProtectedDefault(Finding f) => f.Category == "默认应用" && f.Location.Path.EndsWith("\\UserChoice",StringComparison.OrdinalIgnoreCase);
    public static bool StillSameDefault(Finding f)
    {
        if(f.Category!="默认应用" || f.ValueName==null) return false;
        return string.Equals(Read(f.Location,f.ValueName),f.Program,StringComparison.OrdinalIgnoreCase) && MissingProgId(f.Program,f.Location.View)!=null;
    }
    [DllImport("shlwapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int AssocQueryStringW(uint flags,uint str,string assoc,string? extra,StringBuilder? output,ref uint length);
    public static string? EffectiveExecutable(string extension)
    {
        uint length=0;
        AssocQueryStringW(0,2,extension,null,null,ref length);
        if(length==0 || length>32768) return null;
        var output=new StringBuilder((int)length);
        if(AssocQueryStringW(0,2,extension,null,output,ref length)!=0) return null;
        var path=Environment.ExpandEnvironmentVariables(output.ToString().Trim('"'));
        return File.Exists(path)?path:null;
    }
    public static string? CompleteDefault(Finding f)
    {
        if(f.Category!="默认应用") throw new InvalidOperationException("不是默认应用记录。");
        if(EffectiveExecutable(f.Extension)==null) throw new InvalidOperationException("尚未检测到有效的默认应用。");
        if(IsProtectedDefault(f))
        {
            if(string.Equals(Read(f.Location,"ProgId"),f.Program,StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("系统仍保留原默认关联，请重新指定。");
            return null;
        }
        if(!StillSameDefault(f)) return null;
        return Clean(f with {Removable=true});
    }
    public static string Clean(Finding f)
    {
        if (IsProtectedDefault(f) || (f.Category=="默认应用" && !StillSameDefault(f)) || !f.Removable || MissingExecutable("\""+f.Evidence+"\"")==null) throw new InvalidOperationException("记录已变化或不可清理。");
        using var key = Open(f.Location,true) ?? throw new IOException("注册表项不存在。");
        var keys = new List<SavedKey>();
        if(f.ValueName==null) Capture(key,"",keys);
        else
        {
            if(!key.GetValueNames().Contains(f.ValueName)) throw new IOException("记录已不存在。");
            var values = new List<SavedValue>{SaveValue(key,f.ValueName)};
            if(f.Location.Path.EndsWith("\\OpenWithList",StringComparison.OrdinalIgnoreCase) && f.ValueName.Length==1 && key.GetValue("MRUList") is string) values.Add(SaveValue(key,"MRUList"));
            keys.Add(new("",values.ToArray()));
        }
        Directory.CreateDirectory(BackupDirectory);
        var file=Path.Combine(BackupDirectory,Guid.NewGuid()+".json");
        File.WriteAllText(file,JsonSerializer.Serialize(new Backup(f.Location,f.ValueName,keys.ToArray()),new JsonSerializerOptions{WriteIndented=true}));
        if(f.ValueName!=null)
        {
            key.DeleteValue(f.ValueName,true);
            if(keys[0].Values.Any(x=>x.Name=="MRUList") && key.GetValue("MRUList") is string mru) key.SetValue("MRUList",mru.Replace(f.ValueName,""),RegistryValueKind.String);
        }
        else
        {
            key.Close();
            var i=f.Location.Path.LastIndexOf('\\');
            using var parent=Open(f.Location with {Path=f.Location.Path[..i]},true) ?? throw new IOException("父项不存在。");
            parent.DeleteSubKeyTree(f.Location.Path[(i+1)..]);
        }
        return file;
    }
    public static void Restore(string file)
    {
        var b=JsonSerializer.Deserialize<Backup>(File.ReadAllText(file)) ?? throw new IOException("备份无效。");
        var p=b.Location.Path;
        if (!(p.StartsWith(Classes+"\\",StringComparison.OrdinalIgnoreCase)||p.StartsWith(FileExts+"\\",StringComparison.OrdinalIgnoreCase)) || p.Contains("\\UserChoice",StringComparison.OrdinalIgnoreCase) || !Hives.Contains(b.Location.Hive) || !Views.Contains(b.Location.View)) throw new IOException("备份路径不受支持。");
        using var root=RegistryKey.OpenBaseKey(b.Location.Hive,b.Location.View);
        foreach(var k in b.Keys)
        {
            using var dest=root.CreateSubKey(p+(k.RelativePath.Length==0?"":"\\"+k.RelativePath));
            foreach(var v in k.Values)
            {
                object value=v.Kind switch {
                    RegistryValueKind.String or RegistryValueKind.ExpandString => JsonSerializer.Deserialize<string>(v.Data)!,
                    RegistryValueKind.MultiString => JsonSerializer.Deserialize<string[]>(v.Data)!,
                    RegistryValueKind.DWord => JsonSerializer.Deserialize<int>(v.Data),
                    RegistryValueKind.QWord => JsonSerializer.Deserialize<long>(v.Data),
                    RegistryValueKind.Binary or RegistryValueKind.None => JsonSerializer.Deserialize<byte[]>(v.Data)!,
                    _=>throw new IOException("不支持的注册表值类型")};
                dest.SetValue(v.Name,value,v.Kind);
            }
        }
    }
    [DllImport("shell32.dll")]
    static extern void SHChangeNotify(uint eventId,uint flags,IntPtr item1,IntPtr item2);
    public static void Refresh() => SHChangeNotify(0x08000000,0,IntPtr.Zero,IntPtr.Zero);
}

sealed class MainWindow : Form
{
    readonly DataGridView grid = new() { Dock=DockStyle.Fill, AllowUserToAddRows=false, AllowUserToDeleteRows=false, RowHeadersVisible=false, AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill, SelectionMode=DataGridViewSelectionMode.FullRowSelect };
    readonly Label status = new() { Dock=DockStyle.Bottom, Height=32, Text="点击扫描开始。" };
    readonly FlowLayoutPanel bar = new() { Dock=DockStyle.Top, Height=75, AutoScroll=true, Padding=new Padding(6) };
    readonly TextBox log = new() { Dock=DockStyle.Bottom, Height=110, Multiline=true, ReadOnly=true, ScrollBars=ScrollBars.Vertical };
    readonly FlowLayoutPanel searchBar = new() { Dock=DockStyle.Top, AutoSize=true, AutoSizeMode=AutoSizeMode.GrowAndShrink, WrapContents=true, Padding=new Padding(6), Visible=false };
    readonly TextBox searchText = new() { Width=240, PlaceholderText="输入关键词（不区分大小写）" };
    readonly CheckBox allColumns = new() { Text="全部列", AutoSize=true, Checked=true };
    readonly List<CheckBox> searchColumns = [];
    int scanErrors;
    List<Finding> findings=[];
    bool busy;
    bool updatingSelection;
    public MainWindow()
    {
        Text="OpenWith Cleaner - 打开方式清理";
        using (var stream = typeof(MainWindow).Assembly.GetManifestResourceStream("OpenWithCleaner.AppIcon"))
        {
            if (stream != null)
            {
                using var icon = new Icon(stream);
                Icon = (Icon)icon.Clone();
            }
        }
        Width=1200; Height=700; MinimumSize=new Size(850,450); StartPosition=FormStartPosition.CenterScreen;
        Font=new Font("Microsoft YaHei UI",9);
        grid.Columns.Add(new DataGridViewCheckBoxColumn { Name="Selected",HeaderText="选择",FillWeight=25 });
        foreach(var (name,weight) in new[]{("状态",65),("类型",65),("扩展名",45),("程序 / ProgID",100),("失效路径",180),("注册表位置",200)}) grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText=name,ReadOnly=true,FillWeight=weight });
        grid.CurrentCellDirtyStateChanged += (_,_)=> { if(grid.IsCurrentCellDirty) grid.CommitEdit(DataGridViewDataErrorContexts.Commit); };
        grid.CellValueChanged += (_,e)=> {
            if(updatingSelection || e.RowIndex<0 || e.ColumnIndex!=0 || grid.Rows[e.RowIndex].Cells[0].Value is not true || grid.Rows[e.RowIndex].Tag is not Finding selected) return;
            updatingSelection=true;
            try
            {
                foreach(DataGridViewRow row in grid.Rows)
                    if(row.Index!=e.RowIndex && row.Tag is Finding other && (!selected.Removable || !other.Removable)) row.Cells[0].Value=false;
            }
            finally { updatingSelection=false; }
        };
        Controls.Add(grid); Controls.Add(log); Controls.Add(status); Controls.Add(searchBar); Controls.Add(bar);
        BuildSearch();
        AddButton("扫描残留",async ()=>await Scan());
        AddButton("搜索 (Ctrl+F)",()=>{ ShowSearch(); return Task.CompletedTask; });
        AddButton("全选可清理项",()=>{ SelectAll(true); return Task.CompletedTask; });
        AddButton("取消全选",()=>{ SelectAll(false); return Task.CompletedTask; });
        AddButton("清理选中项",async ()=>await Clean());
        AddButton("逐项恢复默认应用",async ()=>{ await Clean(true); });
        AddButton("打开备份目录",()=>{ Directory.CreateDirectory(RegistryEngine.BackupDirectory); Process.Start(new ProcessStartInfo(RegistryEngine.BackupDirectory){UseShellExecute=true}); return Task.CompletedTask; });
        AddButton("恢复备份",async ()=>await Restore());
    }
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if(keyData==(Keys.Control|Keys.F)) { if(!busy) ShowSearch(); return true; }
        if(keyData==Keys.Escape && searchBar.Visible && searchBar.ContainsFocus && !busy) { CloseSearch(); return true; }
        return base.ProcessCmdKey(ref msg,keyData);
    }
    void ShowSearch()
    {
        searchBar.Visible=true;
        searchText.Focus();
        searchText.SelectAll();
    }
    void CloseSearch()
    {
        searchText.Clear();
        searchBar.Visible=false;
        grid.Focus();
    }
    void BuildSearch()
    {
        searchBar.Controls.Add(new Label { Text="搜索：",AutoSize=true,Margin=new Padding(3,7,3,3) });
        searchBar.Controls.Add(searchText);
        var clear=new Button { Text="清空",AutoSize=true };
        clear.Click+=(_,_)=>{ searchText.Clear(); searchText.Focus(); };
        searchBar.Controls.Add(clear);
        var close=new Button { Text="关闭",AutoSize=true };
        close.Click+=(_,_)=>CloseSearch();
        searchBar.Controls.Add(close);
        searchBar.Controls.Add(allColumns);
        foreach(DataGridViewColumn column in grid.Columns)
        {
            if(column.Index==0) continue;
            var check=new CheckBox { Text=column.HeaderText,AutoSize=true,Checked=true,Enabled=false };
            searchColumns.Add(check);
            searchBar.Controls.Add(check);
            check.CheckedChanged+=(_,_)=>ApplySearch();
        }
        allColumns.CheckedChanged+=(_,_)=>{
            foreach(var check in searchColumns) check.Enabled=!allColumns.Checked;
            ApplySearch();
        };
        searchText.TextChanged+=(_,_)=>ApplySearch();
    }
    static string[] Values(Finding f) => [f.Removable?"可清理":"需重新选择",f.Category,f.Extension,f.Program,f.Evidence,$"{f.Location.Hive} [{f.Location.View}]\\{f.Location.Path} {f.ValueName}"];
    void ApplySearch(bool preserveSelection=true)
    {
        if(grid.IsCurrentCellInEditMode) grid.EndEdit();
        var checkedItems=new HashSet<Finding>();
        if(preserveSelection)
            foreach(DataGridViewRow row in grid.Rows)
                if(row.Cells[0].Value is true && row.Tag is Finding f) checkedItems.Add(f);
        string query=searchText.Text.Trim();
        updatingSelection=true;
        try
        {
            grid.Rows.Clear();
            foreach(var f in findings)
            {
                var values=Values(f);
                if(query.Length!=0 && !values.Where((v,i)=>allColumns.Checked || searchColumns[i].Checked).Any(v=>v.Contains(query,StringComparison.OrdinalIgnoreCase))) continue;
                int index=grid.Rows.Add(new object[] { checkedItems.Contains(f), values[0], values[1], values[2], values[3], values[4], values[5] });
                grid.Rows[index].Tag=f;
            }
        }
        finally { updatingSelection=false; }
        status.Text=$"显示 {grid.Rows.Count} / {findings.Count} 项；当前可批量清理 {grid.Rows.Cast<DataGridViewRow>().Count(r=>r.Tag is Finding f && f.Removable)} 项；扫描异常 {scanErrors} 项。";
        if(query.Length!=0 && !allColumns.Checked && !searchColumns.Any(c=>c.Checked)) status.Text+=" 未选择搜索列。";
    }
    void AddButton(string title,Func<Task> action)
    {
        var b=new Button { Text=title,AutoSize=true,Height=32 };
        b.Click+=async (_,_)=>{ if(busy)return; try { await action(); } catch(Exception e) { Write(e.ToString()); MessageBox.Show(this,e.Message,"错误"); } };
        bar.Controls.Add(b);
    }
    void Write(string s) => log.AppendText($"[{DateTime.Now:HH:mm:ss}] {s}{Environment.NewLine}");
    void SetBusy(bool value) { busy=value; bar.Enabled=!value; searchBar.Enabled=!value; grid.Enabled=!value; UseWaitCursor=value; }
    void SelectAll(bool value) { updatingSelection=true; try { foreach(DataGridViewRow row in grid.Rows) row.Cells[0].Value=value && row.Tag is Finding f && f.Removable; } finally { updatingSelection=false; } }
    async Task Scan()
    {
        SetBusy(true); status.Text="正在扫描……";
        try
        {
            var errors=new List<string>();
            findings=await Task.Run(()=>RegistryEngine.Scan(errors.Add));
            scanErrors=errors.Count;
            ApplySearch(false);
            foreach(var e in errors.Distinct().Take(30)) Write(e);
        }
        finally { SetBusy(false); }
    }
    async Task RepairDefault(Finding f)
    {
        SetBusy(true);
        try
        {
            if(!RegistryEngine.StillSameDefault(f)) { Write("默认关联已变化，请重新扫描。"); return; }
            status.Text=$"正在恢复 {f.Extension} 的默认应用……";
            while(true)
            {
                Process.Start(new ProcessStartInfo("ms-settings:defaultapps"){UseShellExecute=true});
                try { Clipboard.SetText(f.Extension); } catch { }
                var answer=MessageBox.Show(this,$"请在 Windows 默认应用设置中搜索 {f.Extension}（可手动输入扩展名），选择一个有效的应用并保存。完成后返回此窗口，点击确定进行校验；取消则停止本项处理。\n\n原关联：{f.Program}","逐项恢复默认应用",MessageBoxButtons.OKCancel,MessageBoxIcon.Information);
                if(answer!=DialogResult.OK) { Write($"已取消恢复 {f.Extension}。"); break; }
                RegistryEngine.Refresh();
                try
                {
                    var backup=await Task.Run(()=>RegistryEngine.CompleteDefault(f));
                    Write($"已恢复 {f.Extension}；当前程序：{RegistryEngine.EffectiveExecutable(f.Extension)}"+(backup==null?"":"；备份 "+backup));
                    break;
                }
                catch(Exception e)
                {
                    Write($"尚未完成 {f.Extension}：{e.Message}");
                    if(MessageBox.Show(this,e.Message+"\n是否重新指定？","校验未通过",MessageBoxButtons.RetryCancel,MessageBoxIcon.Warning)!=DialogResult.Retry) break;
                }
            }
        }
        finally { SetBusy(false); }
        await Scan();
    }
    async Task Clean(bool defaultsOnly=false)
    {
        grid.EndEdit();
        var selected=grid.Rows.Cast<DataGridViewRow>().Where(r=>r.Cells[0].Value is true).Select(r=>r.Tag).OfType<Finding>().ToList();
        if(selected.Count==0) return;
        if(selected.Any(f=>!f.Removable))
        {
            if(selected.Count!=1) { MessageBox.Show(this,"默认应用只能逐项恢复。"); return; }
            await RepairDefault(selected[0]);
            return;
        }
        if(defaultsOnly) { MessageBox.Show(this,"请勾选一项需要重新选择的默认应用。"); return; }
        if(MessageBox.Show(this,$"清理选中的 {selected.Count} 项？每项删除前都会备份。","清理",MessageBoxButtons.OKCancel,MessageBoxIcon.Warning)!=DialogResult.OK)return;
        SetBusy(true);
        try
        {
            foreach(var f in selected.OrderBy(x=>x.ValueName==null?1:0))
            {
                try { var path=await Task.Run(()=>RegistryEngine.Clean(f)); Write($"已清理 {f.Program}；备份 {path}"); }
                catch(Exception e) { Write($"未完成 {f.Program}：{e.Message}"); }
            }
            RegistryEngine.Refresh();
        }
        finally { SetBusy(false); }
        await Scan();
    }
    async Task Restore()
    {
        Directory.CreateDirectory(RegistryEngine.BackupDirectory);
        using var dialog=new OpenFileDialog { InitialDirectory=RegistryEngine.BackupDirectory,Filter="清理备份 (*.json)|*.json",Multiselect=true };
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        if(MessageBox.Show(this,"恢复备份可能覆盖同名注册表值，请仅使用本程序生成的可信备份。","恢复",MessageBoxButtons.OKCancel,MessageBoxIcon.Warning)!=DialogResult.OK)return;
        SetBusy(true);
        try { foreach(var file in dialog.FileNames) { try { await Task.Run(()=>RegistryEngine.Restore(file)); Write("已恢复 "+file); } catch(Exception e) { Write(e.Message); } } RegistryEngine.Refresh(); }
        finally { SetBusy(false); }
        await Scan();
    }
}
