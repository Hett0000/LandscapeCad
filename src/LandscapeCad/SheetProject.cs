using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Drawing;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using Autodesk.AutoCAD.Windows;
using View=System.Windows.Forms.View;
using DataGridView=System.Windows.Forms.DataGridView;
using Cad=Autodesk.AutoCAD.ApplicationServices.Core.Application;
using Forms=System.Windows.Forms;
using Exception=System.Exception;
using Color=System.Drawing.Color;
using Font=System.Drawing.Font;

namespace CadPlugins.LandscapeCad
{
    internal static class SheetUi
    {
        internal static readonly Color Teal=Color.FromArgb(10,102,101);
        internal static readonly Color ReviewRed=Color.FromArgb(214,24,34);
        internal static Button Button(string label,Action run,int width=76,bool accent=false)
        {
            var b=new Button{Width=width,Text=label,Height=27,Margin=new Padding(2),FlatStyle=FlatStyle.Flat,
                BackColor=accent?Teal:Color.White,ForeColor=accent?Color.White:Color.FromArgb(27,58,72)};
            b.FlatAppearance.BorderColor=accent?Teal:Color.FromArgb(193,208,214);
            b.Click+=(s,e)=>{try{run();}catch(OperationCanceledException){}catch(Exception ex){MessageBox.Show(ex.Message,"管理出图");}};
            return b;
        }
        internal static ComboBox Combo(IEnumerable<string> values,int width=110,bool edit=false)
        {
            var c=new ComboBox{DropDownStyle=edit?ComboBoxStyle.DropDown:ComboBoxStyle.DropDownList,Width=width,Margin=new Padding(3,5,3,2)};
            c.Items.AddRange(values.ToArray());if(c.Items.Count!=0)c.SelectedIndex=0;return c;
        }
        internal static Label Caption(string s)=>new Label{Text=s,AutoSize=true,Margin=new Padding(5,9,2,0)};
        internal static FlowLayoutPanel Bar(params Control[] items)
        {
            var f=new FlowLayoutPanel{Dock=DockStyle.Top,Height=33,WrapContents=false};
            f.Controls.AddRange(items);return f;
        }
        internal static string Folder(string previous)
        {
            using(var dialog=new FolderBrowserDialog{SelectedPath=previous??"",Description="选择文件夹"})
            {if(dialog.ShowDialog()!=DialogResult.OK)throw new OperationCanceledException();return dialog.SelectedPath;}
        }
        internal static void Init(Form form,string title,int w,int h)
        {
            form.Text=title;form.Font=new Font("Microsoft YaHei UI",9);form.BackColor=Color.White;
            form.Padding=new Padding(9);form.StartPosition=FormStartPosition.CenterScreen;
            form.ClientSize=new Size(w,h);form.MinimumSize=new Size(w+12,Math.Min(h+35,460));
            form.ShowInTaskbar=false;
        }
        internal static void Queue(string command)
        {
            var doc=Cad.DocumentManager.MdiActiveDocument;
            if(doc==null||!string.IsNullOrEmpty(doc.CommandInProgress))throw new InvalidOperationException("请先结束当前命令。");
            doc.Window.Focus();doc.SendStringToExecute(command+"\n",true,false,false);
        }
        internal static string Ask(string prompt,string value)=>Microsoft.VisualBasic.Interaction.InputBox(prompt,"管理出图",value).Trim();
    }

    public sealed class SheetProject
    {
        public string Root="";
        public bool Recursive=true;
        public List<SheetPage> Changes=new List<SheetPage>();
        public List<SheetPage> PreviousCorrections=new List<SheetPage>();
        public List<string> Omit=new List<string>();
        internal bool DirectMask(string path)=>Omit.Contains(path,StringComparer.OrdinalIgnoreCase);
        internal bool Masked(string path)=>!string.IsNullOrEmpty(path)&&Omit.Any(m=>
            !string.IsNullOrWhiteSpace(m)&&(path.Equals(m,StringComparison.OrdinalIgnoreCase)||
                path.StartsWith(m.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase)));

        internal SheetProject ForRefresh(ISet<string> scanned)
        {
            // Keep user-created frames and corrections from files outside this scan.
            // Do not change the active project if the user stops the scan.
            var next=(SheetProject)MemberwiseClone();
            var old=Changes.Where(p=>scanned.Contains(p.File)&&!p.Frame.StartsWith("@manual")).ToList();
            next.Changes=Changes.Except(old).ToList();
            next.PreviousCorrections=old.Concat(PreviousCorrections).GroupBy(p=>p.Key).Select(g=>g.First()).ToList();
            return next;
        }
    }

    internal static class SheetLibrary
    {
        internal static SheetProject Project=new SheetProject();
        internal static List<SheetPage> Pages=new List<SheetPage>();
        internal static HashSet<string> Selected=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        internal static List<SheetPage> Transfer;
        internal static event Action Changed;
        internal static event Action MasksChanged;
        internal static readonly string Home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"LandscapeCad","Sheets");
        internal static readonly ProjectJson Json=new ProjectJson(large:true);
        internal static string Last=>File.Exists(Path.Combine(Home,"last.txt"))?File.ReadAllText(Path.Combine(Home,"last.txt")):"";
        internal static List<string> Recent(string directory)
        {
            var roots=new List<string>();
            if(!Directory.Exists(directory))return roots;
            foreach(var path in Directory.EnumerateFiles(directory,"*.json").OrderByDescending(File.GetLastWriteTimeUtc))
            {
                try
                {
                    var root=Json.Deserialize<SheetProject>(File.ReadAllText(path))?.Root;
                    if(!string.IsNullOrWhiteSpace(root)&&Path.IsPathRooted(root)&&!roots.Contains(root,StringComparer.OrdinalIgnoreCase))
                        roots.Add(root);
                    if(roots.Count==12)break;
                }
                catch(Exception ex) when(ex is IOException||ex is UnauthorizedAccessException||ex is ArgumentException||ex is InvalidOperationException)
                { System.Diagnostics.Trace.WriteLine(ex.Message); }
            }
            return roots;
        }
        private static string Name(string root)
        {
            using(var hash=System.Security.Cryptography.SHA256.Create())
                return Path.Combine(Home,BitConverter.ToString(hash.ComputeHash(System.Text.Encoding.UTF8.GetBytes(root.ToUpperInvariant())))+".json");
        }
        static bool UnderActiveProject(string root)=>!string.IsNullOrEmpty(Project.Root)&&
            root.StartsWith(Project.Root.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase);
        internal static SheetProject Config(string root)
        {
            if(string.Equals(root,Project.Root,StringComparison.OrdinalIgnoreCase)||UnderActiveProject(root))return Project;
            return File.Exists(Name(root))?Json.Deserialize<SheetProject>(File.ReadAllText(Name(root))):new SheetProject();
        }
        internal static void Save()
        {
            if(Project.Root=="")return;
            Directory.CreateDirectory(Home);
            string dest=Name(Project.Root),temp=dest+"."+Guid.NewGuid().ToString("N");
            File.WriteAllText(temp,Json.Serialize(Project));
            if(File.Exists(dest))File.Replace(temp,dest,null);else File.Move(temp,dest);
            File.WriteAllText(Path.Combine(Home,"last.txt"),Project.Root);
        }
        internal static string Stamp(string f)
        {
            if(string.IsNullOrWhiteSpace(f))return "";
            var info=new FileInfo(f);
            return info.Exists?info.LastWriteTimeUtc.Ticks+"/"+info.Length:"";
        }
        internal static Document Find(string file)=>Cad.DocumentManager.Cast<Document>().FirstOrDefault(d=>string.Equals(d.Name,file,StringComparison.OrdinalIgnoreCase));
        // Store uncorrected results only. The project tree and directory editor mutate their copies.
        sealed class Snapshot
        {
            internal readonly object Version=new object();
            internal readonly long Started=DateTime.UtcNow.Ticks;
            internal readonly FrameRecognition Rules=FrameRecognition.Current;
            internal string Pages;
            internal Dictionary<string,string> Files;
            internal bool Current=>Files.All(k=>k.Value!=""&&Stamp(k.Key)==k.Value&&Find(k.Key)==null);
        }
        static readonly Dictionary<string,Snapshot> cache=new Dictionary<string,Snapshot>(StringComparer.OrdinalIgnoreCase);
        internal static bool CurrentForPrint(string file,string stamp,IEnumerable<SheetPage> pages)
        {
            if(!cache.TryGetValue(file,out var snapshot)||!snapshot.Rules.Covers(FrameRecognition.Current))return false;
            // Some DWG writers round the timestamp to seconds. A second save in
            // the same interval can leave both the timestamp and length identical.
            foreach(var value in snapshot.Files.Values){
                int slash=value.IndexOf('/');
                if(slash>0&&long.TryParse(value.Substring(0,slash),out long ticks)&&
                    ticks%TimeSpan.TicksPerSecond==0&&Math.Abs(snapshot.Started-ticks)<2*TimeSpan.TicksPerSecond){
                    cache.Remove(file);
                    return false;
                }
            }
            if(!pages.All(p=>p.ScanVersion==snapshot.Version&&p.Stamp==stamp))return false;
            // The caller has already opened the source read-only and checked its stamp.
            return snapshot.Files.Count==1||snapshot.Current;
        }
        internal static void Invalidate(string file=null)
        {
            if(file==null){cache.Clear();return;}
            foreach(string path in cache.Where(pair=>pair.Value.Files.ContainsKey(file)).Select(pair=>pair.Key).ToList())
                cache.Remove(path);
        }
        internal static void CloseProject()
        {
            Project=new SheetProject();
            Pages=new List<SheetPage>();
            Selected.Clear();
            Transfer=null;
            Invalidate();
            Changed?.Invoke();
        }
        internal static List<SheetPage> Scan(string file,SheetScan.Batch batch=null)
        {
            var doc=Find(file);
            var stamp=Stamp(file);
            List<SheetPage> list;
            if(doc!=null)
            {
                cache.Remove(file);
                using(doc.LockDocument())list=SheetScan.Read(doc.Database,doc.Name);
            }
            else
            {
                var rules=FrameRecognition.Current;
                if(cache.TryGetValue(file,out var previous)&&previous.Rules.Covers(rules)&&previous.Current){
                    list=Json.Deserialize<List<SheetPage>>(previous.Pages);
                    foreach(var p in list)p.ScanVersion=previous.Version;
                    if(previous.Rules!=rules){
                        list.RemoveAll(p=>p.Valid&&!rules.Accept(p.WidthMm,p.HeightMm));
                        if(list.Count==0)list.Add(new SheetPage{File=file,Frame="@layout",Warning="图幅已过滤",Stamp=stamp});
                    }
                    return list;
                }
                cache.Remove(file);
                var item=new Snapshot{Files=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase){{file,stamp}}};
                bool resolved=true;
                using(var db=new Database(false,true)){
                    db.ReadDwgFile(file,FileOpenMode.OpenForReadAndAllShare,false,null);
                    try{list=SheetScan.Read(db,file,item.Files,batch??new SheetScan.Batch());}
                    catch(SheetScan.NeedsResolution){
                        db.CloseInput(true);
                        try{db.ResolveXrefs(false,false);}catch(Autodesk.AutoCAD.Runtime.Exception){resolved=false;}
                        list=SheetScan.Read(db,file,item.Files);
                    }
                }
                foreach(var p in list)p.Stamp=stamp;
                if(resolved&&item.Current){
                    if(cache.Count>=512)cache.Clear();
                    item.Pages=Json.Serialize(list);
                    foreach(var p in list)p.ScanVersion=item.Version;
                    cache[file]=item;
                }
                return list;
            }
            foreach(var p in list)p.Stamp=stamp;
            return list;
        }
        internal static bool Included(SheetPage page)=>!Project.Masked(page.File);
        internal static void ChangeMask(string path,bool mask,Action persist)
        {
            var old=Project.Omit;
            Project.Omit=path==null?new List<string>():old.Where(s=>!string.Equals(s,path,StringComparison.OrdinalIgnoreCase)).ToList();
            if(mask&&path!=null)Project.Omit.Add(path);
            try{persist();}
            catch{Project.Omit=old;throw;}
            Review(Project,Pages);
            Selected.IntersectWith(Pages.Where(p=>p.HasFrame&&Included(p)).Select(p=>p.Key));
            Transfer?.RemoveAll(p=>!Included(p));
            MasksChanged?.Invoke();
        }
        static void Review(SheetProject project,List<SheetPage> pages,List<SheetPage> changed=null)
        {
            var included=pages.Where(p=>!project.Masked(p.File)).ToList();
            foreach(var p in pages.Where(p=>project.Masked(p.File)))p.PrintIssue="";
            foreach(var p in pages.Where(x=>x.Warning.Contains("重复图号")))
                p.Warning=string.Join("、",p.Warning.Split('、').Where(s=>s!="重复图号"));
            foreach(var group in included.Where(p=>p.Valid&&p.Number!="").GroupBy(p=>p.Number,StringComparer.OrdinalIgnoreCase).Where(g=>g.Count()>1))
                foreach(var p in group)p.Warn("重复图号");
            LandscapePlotter.Inspect(changed==null?included:changed.Where(p=>!project.Masked(p.File)));
        }
        internal static void RefreshFile(string file)
        {
            bool Same(SheetPage p)=>string.Equals(p.File,file,StringComparison.OrdinalIgnoreCase);
            int index=Pages.FindIndex(Same);
            if(index<0)throw new InvalidOperationException("该文件已不在当前工程。");
            Invalidate(file);
            var fresh=Scan(file);
            var next=Project.ForRefresh(new HashSet<string>(StringComparer.OrdinalIgnoreCase){file});
            foreach(var fix in next.Changes.Where(Same)){
                var manual=Json.Deserialize<SheetPage>(Json.Serialize(fix));
                manual.IssueDate=null;
                if(Stamp(file)!=fix.Stamp)manual.Warn("文件已变更，请复核");
                fresh.Add(manual);
            }
            var list=Pages.Where(p=>!Same(p)).ToList();
            list.InsertRange(index,fresh);
            Review(next,list,fresh);
            bool changed=Project.Changes.Count!=next.Changes.Count;
            Project=next;Pages=list;
            Selected.IntersectWith(list.Where(p=>p.HasFrame&&Included(p)).Select(p=>p.Key));
            if(changed)Save();
            Changed?.Invoke();
        }
        internal static string Chapter(string path,string root)
        {
            var dir=Path.GetDirectoryName(path)??"";
            return !string.IsNullOrEmpty(root)&&dir.StartsWith(root.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase)?
                dir.Substring(root.TrimEnd('\\').Length+1):"工程图纸";
        }
        internal static List<SheetPage> OutputFolder(string root,bool recursive)
        {
            // A source subfolder is still part of the current project. Do not
            // switch projects or persist inherited masks as separate settings.
            root=Path.GetFullPath(root);
            if(!UnderActiveProject(root))return Open(root,recursive);
            if(Project.Masked(root))return new List<SheetPage>();
            var scope=new SheetProject{Omit=Project.Omit,Changes=Project.Changes.Where(p=>
                p.File.StartsWith(root.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase)).ToList()};
            return Open(root,recursive,config:scope,detached:true);
        }
        internal static List<SheetPage> Open(string root,bool recursive,Action<int,int,string> progress=null,SheetProject config=null,bool refresh=false,bool save=true,bool detached=false)
        {
            root=Path.GetFullPath(root);
            var next=config??(File.Exists(Name(root))?Json.Deserialize<SheetProject>(File.ReadAllText(Name(root))):new SheetProject());
            var scanned=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var files=new List<string>();
            var list=new List<SheetPage>();var folders=new Stack<string>();folders.Push(root);
            while(folders.Count>0)
            {
                var folder=folders.Pop();
                try
                {
                    if(recursive)
                        foreach(var dir in Directory.GetDirectories(folder).OrderByDescending(SheetPage.Natural))
                            if((File.GetAttributes(dir)&FileAttributes.ReparsePoint)==0)folders.Push(dir);
                    files.AddRange(Directory.GetFiles(folder,"*.dwg").OrderBy(SheetPage.Natural));
                }
                catch(Exception e) when(e is UnauthorizedAccessException||e is IOException){list.Add(new SheetPage{File=folder,Warning=e.Message});}
            }
            var batch=new SheetScan.Batch();
            var changes=next.Changes.ToLookup(p=>p.File,StringComparer.OrdinalIgnoreCase);
            for(int i=0;i<files.Count;i++)
            {
                var file=files[i];
                progress?.Invoke(i,files.Count,Path.GetFileName(file));
                try
                {
                    var pages=Scan(file,batch);
                    if(refresh)scanned.Add(file);
                    foreach(var fix in changes[file])
                    {
                        if(refresh&&!fix.Frame.StartsWith("@manual"))continue;
                        var target=pages.FindIndex(p=>p.Key==fix.Key);
                        if(target<0&&!fix.Frame.StartsWith("@manual"))continue;
                        var restored=Json.Deserialize<SheetPage>(Json.Serialize(fix));
                        restored.IssueDate=null;
                        if(Stamp(file)!=fix.Stamp)restored.Warn("文件已变更，请复核");
                        if(target>=0)
                        {
                            var orig=pages[target];
                            restored.IssueDate=orig.IssueDate;
                            if(!fix.Manual){restored.X=orig.X;restored.Y=orig.Y;restored.W=orig.W;restored.H=orig.H;restored.Angle=orig.Angle;}
                            pages[target]=restored;
                        }
                        else pages.Add(restored);
                    }
                    list.AddRange(pages);
                }
                catch(Exception ex){list.Add(new SheetPage{File=file,Warning=ex.Message});}
            }
            progress?.Invoke(files.Count,files.Count,"");
            if(refresh)next=next.ForRefresh(scanned);
            next.Root=root;next.Recursive=recursive;
            var stale=next.Changes.Where(fix=>!list.Any(p=>p.Key==fix.Key)&&!next.Masked(fix.File)).ToList();
            foreach(var fix in stale)list.Add(new SheetPage{File=fix.File,Space=fix.Space,Title=fix.Title,Number=fix.Number,Warning="校正来源失联，请重新核对"});
            Review(next,list);
            if(detached)return list.Where(Included).ToList();
            if(Project.Root!=root)Selected.Clear();
            Project=next;Pages=list;Selected.IntersectWith(list.Where(p=>p.HasFrame&&Included(p)).Select(p=>p.Key));
            if(save)Save();
            Changed?.Invoke();
            return Pages;
        }
        internal static void Remember(SheetPage page)
        {
            Project.Changes.RemoveAll(p=>p.Key==page.Key);page.Stamp=Stamp(page.File);
            Project.Changes.Add(page);Save();Changed?.Invoke();
        }
        internal static List<SheetPage> Choose()=>Choose(out _);
        internal static List<SheetPage> Choose(out string path)
        {
            path=Project.Root;
            if(Transfer!=null){var list=Transfer;Transfer=null;return list.Where(Included).ToList();}
            path=ProjectFolderDialog.Choose(IntPtr.Zero,Project.Root==""?Last:Project.Root);
            return OutputFolder(path,Project.Recursive).Where(p=>p.Valid&&Included(p)).ToList();
        }
    }

    internal sealed class SheetPanel:UserControl
    {
        static PaletteSet palette;
        static SheetPanel projectPanel;
        internal readonly ContextMenuStrip More=new ContextMenuStrip();
        readonly ProjectTree tree=new ProjectTree{Dock=DockStyle.Fill,HideSelection=false,ShowNodeToolTips=false,ItemHeight=23};
        readonly ComboBox mode=SheetUi.Combo(new[]{"文件夹","文件","图号"},69);
        readonly TextBox query=new TextBox{Width=139,Margin=new Padding(2,5,2,0)};
        readonly CheckBox recursive=new CheckBox{Text="子目录",AutoSize=true,Checked=true,Margin=new Padding(4,6,0,0)};
        readonly CheckBox warn=new CheckBox{Text="待核",AutoSize=true,Margin=new Padding(3,6,0,0)};
        readonly ToolTip tips=new ToolTip{InitialDelay=290,ReshowDelay=100};
        readonly Label status=new Label{AutoEllipsis=true,Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleRight,ForeColor=Color.FromArgb(68,89,105)};
        readonly ImageList icons=ProjectIcons.Create(18);
        int expandTo=(int)ProjectIcon.Frame;

        Button Tool(ProjectIcon icon,string text,Action click)
        {
            var b=new ProjectButton("",click,27,icon:icon){AccessibleName=text};
            tips.SetToolTip(b,text);
            return b;
        }

        static TableLayoutPanel Strip(int stretch,params Control[] controls)
        {
            var row=new TableLayoutPanel{Dock=DockStyle.Top,RowCount=1,ColumnCount=controls.Length,Height=32,Margin=Padding.Empty};
            row.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            for(int i=0;i<controls.Length;i++){
                var c=controls[i];
                row.ColumnStyles.Add(i==stretch?new ColumnStyle(SizeType.Percent,100):new ColumnStyle(SizeType.AutoSize));
                if(c.Dock==DockStyle.None)c.Anchor=i==stretch?AnchorStyles.Left|AnchorStyles.Right:AnchorStyles.Left;
                c.Margin=new Padding(2,1,2,1);row.Controls.Add(c,i,0);
            }
            return row;
        }

        void ConfigureToolbar(ContextMenuStrip more)
        {
            tree.ImageList=icons;tree.Indent=17;tree.ItemHeight=24;tree.BorderStyle=BorderStyle.None;
            tree.LineColor=Color.FromArgb(164,181,193);
            Button history=null;
            history=Tool(ProjectIcon.History,"打开历史工程路径",()=>{
                if(busy)return;
                var menu=new ContextMenuStrip{ShowImageMargin=false,ShowItemToolTips=true};
                menu.Items.Add("打开项目路径…",null,(s,e)=>Safe(()=>LoadRoot(ChooseProjectFolder())));
                var paths=SheetLibrary.Recent(SheetLibrary.Home);
                menu.Items.Add(new ToolStripSeparator());
                if(paths.Count==0)menu.Items.Add("暂无历史路径").Enabled=false;
                foreach(var root in paths){
                    var item=menu.Items.Add(root.Replace("&","&&"),null,(s,e)=>Safe(()=>{
                        if(!Directory.Exists(root))throw new DirectoryNotFoundException("无法访问工程文件夹 "+root);
                        LoadRoot(root);
                    }));
                    item.ToolTipText=root;
                }
                menu.Closed+=(s,e)=>BeginInvoke(new Action(menu.Dispose));
                menu.Show(history,0,history.Height);
            });
            var top=Strip(3,new ProjectButton("打开文件夹",()=>{if(!busy)LoadRoot(ChooseProjectFolder());},82,true),history,
                Tool(ProjectIcon.Refresh,"刷新图纸和参照 · Shift 点击强制重读 · 扫描中点击停止",()=>{
                    if(!busy&&(ModifierKeys&Keys.Shift)!=0)SheetLibrary.Invalidate();
                    Reload(true);
                }),recursive,new ProjectButton("更多 ▾",()=>more.Show(Cursor.Position),54));
            more.Items.Add("全部折叠",null,(s,e)=>ExpandTo(-1));
            tips.SetToolTip(query,"查找文件、图号、图名或子图");
            query.AccessibleName="工程搜索";
            var filter=Strip(1,mode,query,warn,
                Tool(ProjectIcon.Folder,"展开至文件夹",()=>ExpandTo(0)),
                Tool(ProjectIcon.Drawing,"展开至 DWG",()=>ExpandTo(1)),
                Tool(ProjectIcon.Frame,"展开至图纸",()=>ExpandTo(2)),
                Tool(ProjectIcon.Number,"展开至图号",()=>ExpandTo(3)));
            var actions=Strip(4,Tool(ProjectIcon.Directory,"图纸目录",()=>Send("LANDCAD_DIRECTORY")),
                Tool(ProjectIcon.Calendar,"批量修改出图日期",()=>Safe(EditDates)),
                Tool(ProjectIcon.Print,"批量打印",()=>Send("LANDCAD_BATCHPLOT")),
                Tool(ProjectIcon.Clear,"清空勾选",()=>{SheetLibrary.Selected.Clear();UpdateRows();}),status);
            actions.Height=34;
            actions.Paint+=(s,e)=>e.Graphics.DrawLine(Pens.Gainsboro,0,actions.Height-1,actions.Width,actions.Height-1);
            Controls.Add(tree);Controls.Add(actions);Controls.Add(filter);Controls.Add(top);
            Disposed+=(s,e)=>{SheetLibrary.Changed-=Build;SheetLibrary.MasksChanged-=UpdateRows;tips.Dispose();more.Dispose();icons.Dispose();};
        }

        internal List<SheetPage> DateTargets()
        {
            // Highlighted rows are independent of the print and directory checkboxes.
            // Descend even into collapsed files, respecting the current search filter.
            var keys=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var sources=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Collect(TreeNode row)
            {
                var page=Page(row);
                if(page!=null){keys.Add(page.Key);return;}
                foreach(TreeNode child in row.Nodes)Collect(child);
            }
            if(tree.SelectedRows.Any()){
                foreach(var row in tree.SelectedRows){
                    if(row.Tag is string path&&row.Nodes.Count==0)sources.Add(path);
                    else Collect(row);
                }
            }else keys.UnionWith(SheetLibrary.Selected);
            var result=OrderedPages().Where(p=>SheetLibrary.Included(p)&&keys.Contains(p.Key)).ToList();
            // Explicitly selected reference DWGs can be excluded from publishing.
            // Only offer local dates, never follow them into an unrelated xref.
            if(sources.Count>0)result.AddRange(SheetLibrary.Pages.Where(p=>sources.Contains(p.File)&&
                p.Frame=="@layout"&&p.IssueDate!=null));
            return result;
        }
        void EditDates()
        {
            var pages=DateTargets();
            if(pages.Count==0)throw new InvalidOperationException(tree.SelectedRows.Any()?
                "所选范围未找到图纸或可识别的图框日期，请检查图签中的日期文字。":
                "请选择图框源文件、DWG 文件或图框行，可用 Ctrl、Shift 多选，无需勾选。");
            using(var window=new SheetDateForm(pages)){
                Autodesk.AutoCAD.ApplicationServices.Application.ShowModalDialog(window);
                if(window.Saved)Reload();
            }
        }

        internal void ExpandTo(int level)
        {
            expandTo=level;
            tree.BeginUpdate();
            try
            {
                void Visit(TreeNode n)
                {
                    if(n.Nodes.Count==0)return;
                    bool nestedFolders=level==(int)ProjectIcon.Folder && n.Nodes.Cast<TreeNode>().Any(c=>c.ImageIndex==(int)ProjectIcon.Folder);
                    if(n.ImageIndex>=level&&!nestedFolders){n.Collapse();return;}
                    n.Expand();
                    foreach(TreeNode child in n.Nodes)Visit(child);
                }
                foreach(TreeNode node in tree.Nodes)Visit(node);
                if(tree.Nodes.Count!=0)tree.TopNode=tree.Nodes[0];
            }
            finally{tree.EndUpdate();}
        }

        static SheetPage target;
        static SheetDetail part;
        static BlockFindMarkers markers;
        bool changing,busy,stop;
        internal static void ShowProject()
        {
            if(palette==null)
            {
                palette=new PaletteSet("工程管理",new Guid("FD0D66BE-4805-4DBA-B6EC-7976E1BD2850")){
                    Style=PaletteSetStyles.ShowCloseButton|PaletteSetStyles.ShowAutoHideButton,
                    DockEnabled=DockSides.Left|DockSides.Right,Size=new Size(355,700),MinimumSize=new Size(310,360)};
                projectPanel=new SheetPanel();
                palette.Add("图纸",projectPanel);
            }
            if(!palette.Visible)projectPanel.recursive.Checked=true;
            palette.Visible=true;
        }
        readonly Dictionary<TreeNode,string> folders=new Dictionary<TreeNode,string>();
        readonly Action persistMask;
        internal SheetPanel(Action saveMask=null)
        {
            persistMask=saveMask??SheetLibrary.Save;
            BackColor=SystemColors.Control;Font=new Font("Microsoft YaHei UI",9);Padding=new Padding(4);
            var more=More;
            void Item(string name,Action action)=>more.Items.Add(name,null,(s,e)=>Safe(action));
            Item("上次工程",()=>LoadRoot(SheetLibrary.Last));
            var close=more.Items.Add("关闭工程",null,(s,e)=>{
                if(busy)stop=true;
                CloseProject();
            });
            more.Opening+=(s,e)=>close.Enabled=busy||SheetLibrary.Project.Root!=""||SheetLibrary.Pages.Count!=0;
            more.Items.Add(new ToolStripSeparator());
            Item("图框识别设置",()=>{
                using(var form=new FrameRecognitionForm())
                    if(Autodesk.AutoCAD.ApplicationServices.Application.ShowModalDialog(form)==DialogResult.OK&&Directory.Exists(SheetLibrary.Project.Root))
                        Reload();
            });
            Item("新建手动图框（当前空间）",()=>SheetUi.Queue("LANDCAD_SHEETFRAME"));
            Item("取消全部屏蔽",()=>SheetLibrary.ChangeMask(null,false,persistMask));
            Item("导出工程配置",()=>{using(var dlg=new Forms.SaveFileDialog{Filter="工程配置|*.json"})if(dlg.ShowDialog()==DialogResult.OK)File.WriteAllText(dlg.FileName,SheetLibrary.Json.Serialize(SheetLibrary.Project));});
            Item("导入工程配置",()=>{using(var dlg=new Forms.OpenFileDialog{Filter="工程配置|*.json"})if(dlg.ShowDialog()==DialogResult.OK){
                var project=SheetLibrary.Json.Deserialize<SheetProject>(File.ReadAllText(dlg.FileName));
                recursive.Checked=project.Recursive;LoadRoot(project.Root,project);}});
            ConfigureToolbar(more);
            mode.SelectedIndexChanged+=(s,e)=>Build();query.TextChanged+=(s,e)=>Build();warn.CheckedChanged+=(s,e)=>Build();
            tree.AfterCheck+=(s,e)=>{if(changing)return;changing=true;try{Tick(e.Node,e.Node.Checked);}finally{changing=false;}Count();};
            tree.NodeMouseClick+=(s,e)=>Safe(()=>{
                if(e.Button==MouseButtons.Right){
                    var menu=MenuFor(e.Node);
                    if(menu!=null){
                        menu.Closed+=(sender,args)=>BeginInvoke(new Action(menu.Dispose));
                        menu.Show(Cursor.Position);
                    }
                    return;
                }
            });
            tree.NodeMouseDoubleClick+=(s,e)=>{if(e.Button==MouseButtons.Left)Safe(()=>Go(e.Node));};
            SheetLibrary.Changed+=Build;SheetLibrary.MasksChanged+=UpdateRows;Build();
        }
        void CloseProject()
        {
            target=null;part=null;
            markers?.Dispose();markers=null;
            SheetLibrary.CloseProject();
            query.Clear();
            warn.Checked=false;
        }
        void Safe(Action a){try{if(!busy)a();}catch(OperationCanceledException){}catch(Exception ex){MessageBox.Show(ex.Message,"工程管理");}}
        void Reload(bool refresh=false){if(busy){stop=true;return;}LoadRoot(SheetLibrary.Project.Root,SheetLibrary.Project,refresh);}
        string ChooseProjectFolder()=>ProjectFolderDialog.Choose(Handle,SheetLibrary.Last);
        void LoadRoot(string path,SheetProject config=null,bool refresh=false)
        {
            if(busy)return;
            if(!Directory.Exists(path)){path=ChooseProjectFolder();config=null;refresh=false;}
            busy=true;stop=false;
            status.TextAlign=ContentAlignment.MiddleLeft;
            try{SheetLibrary.Open(path,recursive.Checked,(done,total,file)=>{
                int percent=total==0?100:(int)(100L*done/total);
                status.Text=$"扫描 {percent}%   {done}/{total}  "+file;
                tips.SetToolTip(status,status.Text+"  · 点击刷新停止");
                status.Refresh();Forms.Application.DoEvents();
                if(stop)throw new OperationCanceledException();
            },config,refresh);}
            finally{busy=false;status.TextAlign=ContentAlignment.MiddleRight;Count();}
        }
        IEnumerable<SheetPage> OrderedPages()
        {
            var framed=SheetLibrary.Pages.Where(p=>p.HasFrame);
            if(mode.SelectedIndex==2)return framed.OrderBy(p=>SheetPage.ByNumber(p.Number),StringComparer.OrdinalIgnoreCase)
                .ThenBy(p=>SheetPage.Natural(p.File));
            return framed.GroupBy(p=>p.File,StringComparer.OrdinalIgnoreCase).SelectMany(g=>g.OrderBy(p=>SheetPage.ByNumber(p.Number),StringComparer.OrdinalIgnoreCase));
        }
        internal List<SheetPage> CommandPages(bool directory)
        {
            var pages=OrderedPages().Where(SheetLibrary.Included).ToList();
            var marked=pages.Where(p=>SheetLibrary.Selected.Contains(p.Key)).ToList();
            return directory&&marked.Count==0?pages:marked;
        }
        void Send(string cmd)
        {
            var pages=CommandPages(cmd=="LANDCAD_DIRECTORY");
            if(pages.Count==0)throw new InvalidOperationException(cmd=="LANDCAD_DIRECTORY"?"请先打开包含图框的工程文件夹。":"请先勾选图纸。");
            SheetUi.Queue(cmd);SheetLibrary.Transfer=pages;
        }

        void Count()
        {
            if(SheetLibrary.Project.Root==""&&SheetLibrary.Pages.Count==0){
                status.Text="未打开工程";
                tips.SetToolTip(status,"打开文件夹，或从历史路径重新打开工程");
                return;
            }
            var frames=SheetLibrary.Pages.Where(p=>p.HasFrame&&SheetLibrary.Included(p)).ToList();
            status.Text=$"图纸 {frames.Count}  待核 {frames.Count(NeedsReview)}  勾选 {SheetLibrary.Selected.Count}";
            tips.SetToolTip(status,status.Text+"\n青绿色 · 无待核提示    红色 · 需要复核\n灰色 · 已屏蔽，不参与校验、打印和目录\n蓝色背景 · 已选中    勾选框 · 纳入操作");
        }
        static bool NeedsReview(SheetPage p)=>p.PrintIssue!=""||p.Warning!=""||p.Details.Any(d=>d.Review);
        static string DetailIssue(SheetDetail detail,ISet<string> repeated)
        {
            if(!detail.Review)return "";
            if(string.IsNullOrWhiteSpace(detail.Number))return "未能确定子图编号，请核对图名附近的索引数字";
            if(repeated.Contains(detail.Number))return "同一图纸上有重复的子图编号 "+detail.Number;
            return "子图编号按距离匹配，请核对图名与编号";
        }
        static IEnumerable<string> Issues(SheetPage p)
        {
            foreach(var issue in p.Warning.Split(new[]{'、'},StringSplitOptions.RemoveEmptyEntries))
                if(issue!="子图待配对")yield return issue;
            if(!string.IsNullOrWhiteSpace(p.PrintIssue))yield return "打印 · "+p.PrintIssue;
            int count=p.Details.Count(d=>d.Review);
            if(count!=0)yield return count+" 个子图待配对，移至子图查看原因";
            else if(p.Warning.Contains("子图待配对"))yield return "子图待配对";
        }
        static string IssueTip(IEnumerable<string> issues)
        {
            var lines=new List<string>();
            foreach(var raw in issues.Distinct()){
                // File access exceptions can include an entire project path.
                var text=raw.Replace('\r',' ').Replace('\n',' ').Trim();
                if(text.Contains(@":\")||text.Contains(@"\\")||text.Contains(":/"))
                    text=text.StartsWith("打印 · ")? "打印配置无法读取，请检查设备及搜索路径":"读取失败，请检查文件路径及访问权限";
                if(text.Length==0||lines.Contains(text))continue;
                lines.Add(text);
            }
            var display=new List<string>();
            foreach(string line in lines){
                if(display.Count>=6){display.Add("另有其他问题，请逐项核对");break;}
                const int width=24;
                for(int i=0;i<line.Length;i+=width){
                    if(i>=width*3){display[display.Count-1]+="…";break;}
                    display.Add((i==0?"• ":"   ")+line.Substring(i,Math.Min(width,line.Length-i)));
                }
            }
            return string.Join(Environment.NewLine,display);
        }
        static SheetPage Page(TreeNode n)=>n?.Tag as SheetPage??n?.Parent?.Tag as SheetPage;

        static int UpdateCheck(TreeNode node)
        {
            // 0 unchecked, 1 checked, 2 partially checked, -1 no sheets.
            int state=-1;
            if(node.Tag is SheetPage p)state=!SheetLibrary.Included(p)?-1:SheetLibrary.Selected.Contains(p.Key)?1:0;
            else if(!(node.Tag is SheetDetail)){
                foreach(TreeNode child in node.Nodes){
                    int value=child.StateImageIndex;
                    if(value<0)continue;
                    if(state<0)state=value;
                    else if(state!=value){state=2;break;}
                }
            }
            if(node.Checked!=(state==1))node.Checked=state==1;
            node.StateImageIndex=state;
            return state;
        }
        void Tick(TreeNode n,bool value)
        {
            void CheckBranch(TreeNode node)
            {
                if(node.StateImageIndex<0)return;
                if(node.Tag is SheetPage p){
                    if(value)SheetLibrary.Selected.Add(p.Key);else SheetLibrary.Selected.Remove(p.Key);
                }
                else foreach(TreeNode child in node.Nodes)CheckBranch(child);
                UpdateCheck(node);
            }
            tree.BeginUpdate();
            try{
                foreach(var row in tree.Targets(n)){
                    CheckBranch(row);
                    for(var a=row.Parent;a!=null;a=a.Parent)UpdateCheck(a);
                }
            }finally{tree.EndUpdate();}
        }

        static TreeNode Node(TreeNodeCollection parent,string label,ProjectIcon image,object tag=null)
        {
            var node=new TreeNode(label,(int)image,(int)image){Tag=tag};
            parent.Add(node);return node;
        }

        string renderedRoot;
        int renderedMode=-1;
        string RowKey(TreeNode n)
        {
            if(n==null)return "";
            if(n.Tag is SheetPage p)return "P"+p.Key;
            if(n.Tag is SheetDetail d)return "D"+Page(n).Key+"|"+d.Source+"|"+d.Number+"|"+d.Name;
            return n.Tag is string path?"F"+path:"R"+folders[n];
        }
        static IEnumerable<TreeNode> Rows(TreeNodeCollection nodes)
        {
            foreach(TreeNode n in nodes){
                yield return n;
                foreach(var child in Rows(n.Nodes))yield return child;
            }
        }
        void UpdateRows()
        {
            // A review/search filter can change membership when duplicate numbers change.
            if(warn.Checked||query.Text.Trim()!=""){Build();return;}
            var top=tree.TopNode;
            changing=true;tree.BeginUpdate();
            try{
                tree.HideIssue();
                StyleRows();
                if(top!=null&&tree.TopNode!=top)tree.TopNode=top;
                Count();
            }finally{tree.EndUpdate();changing=false;}
        }
        void StyleRows()
        {
            var files=SheetLibrary.Pages.ToLookup(p=>p.File,StringComparer.OrdinalIgnoreCase);
            void Style(TreeNode n)
            {
                if(n.Tag is SheetPage page){
                    bool masked=!SheetLibrary.Included(page);
                    bool review=!masked&&NeedsReview(page);
                    n.ForeColor=masked?Color.Gray:review?SheetUi.ReviewRed:SheetUi.Teal;
                    n.ToolTipText=review?IssueTip(Issues(page)):"";
                    var repeated=new HashSet<string>(page.Details.GroupBy(d=>d.Number).Where(g=>g.Count()>1).Select(g=>g.Key));
                    foreach(TreeNode child in n.Nodes){
                        var detail=(SheetDetail)child.Tag;
                        child.ForeColor=masked?Color.Gray:detail.Review?SheetUi.ReviewRed:Color.Empty;
                        child.ToolTipText=!masked&&detail.Review?DetailIssue(detail,repeated):"";
                    }
                }else{
                    foreach(TreeNode child in n.Nodes)Style(child);
                    string path=n.Tag as string??folders[n];
                    bool masked=SheetLibrary.Project.Masked(path);
                    tree.MarkMask(n,path);
                    if(n.Tag is string){
                        var pages=n.Nodes.Count==0?files[path]:n.Nodes.Cast<TreeNode>().Select(c=>(SheetPage)c.Tag);
                        n.ToolTipText=masked?"":IssueTip(pages.Where(NeedsReview).SelectMany(Issues));
                    }
                    n.ForeColor=masked?Color.Gray:n.ToolTipText!=""?SheetUi.ReviewRed:Color.Empty;
                }
                UpdateCheck(n);
            }
            foreach(TreeNode n in tree.Nodes)Style(n);
        }
        void Build()
        {
            changing=true;tree.BeginUpdate();
            try
            {
                bool restore=renderedRoot==SheetLibrary.Project.Root&&renderedMode==mode.SelectedIndex&&tree.Nodes.Count>0;
                var expanded=new Dictionary<string,bool>(StringComparer.OrdinalIgnoreCase);
                var anchors=new List<string>();
                string selection=RowKey(tree.SelectedNode);
                string rangeStart=RowKey(tree.RangeStart);
                var highlights=restore?tree.SelectedRows.Select(RowKey).ToArray():Array.Empty<string>();
                if(restore){
                    foreach(var n in Rows(tree.Nodes))if(n.Nodes.Count>0)expanded[RowKey(n)]=n.IsExpanded;
                    for(var n=tree.TopNode;n!=null;n=n.NextVisibleNode)anchors.Add(RowKey(n));
                    for(var n=tree.TopNode?.PrevVisibleNode;n!=null;n=n.PrevVisibleNode)anchors.Add(RowKey(n));
                }
                renderedRoot=SheetLibrary.Project.Root;renderedMode=mode.SelectedIndex;
                tree.ResetRows();folders.Clear();
                string search=query.Text.Trim();
                bool Contains(string text)=>text.IndexOf(search,StringComparison.OrdinalIgnoreCase)>=0;
                bool Matches(SheetPage page)=>(!warn.Checked||(SheetLibrary.Included(page)&&NeedsReview(page)))&&
                    (Contains(page.File+" "+page.Space+" "+page.Label+" "+page.Warning+" "+page.PrintIssue)||page.Details.Any(d=>Contains(d.Label(page.Number))));
                void AddPage(TreeNodeCollection nodes,SheetPage p)
                {
                    string label=p.Label+"   "+p.Paper;
                    if(mode.SelectedIndex==2)label+="  "+p.Scale+"  "+Path.GetFileName(p.File);
                    var node=Node(nodes,label,ProjectIcon.Frame,p);
                    foreach(var d in p.Details.OrderBy(x=>SheetPage.ByNumber(x.Number),StringComparer.OrdinalIgnoreCase))
                        Node(node.Nodes,d.Label(p.Number),ProjectIcon.Number,d);
                }
                var framed=OrderedPages().Where(Matches);
                if(mode.SelectedIndex==2){
                    foreach(var p in framed)AddPage(tree.Nodes,p);
                }else{
                    var groups=framed.ToLookup(p=>p.File,StringComparer.OrdinalIgnoreCase);
                    foreach(var file in SheetLibrary.Pages.GroupBy(p=>p.File,StringComparer.OrdinalIgnoreCase)){
                        string path=file.Key;
                        if(!groups.Contains(path)&&(file.Any(p=>p.HasFrame)||!file.Any(Matches)))continue;
                        var nodes=tree.Nodes;
                        string dir=SheetLibrary.Chapter(path,SheetLibrary.Project.Root);
                        if(mode.SelectedIndex==0&&!string.Equals(Path.GetDirectoryName(path)?.TrimEnd('\\'),SheetLibrary.Project.Root.TrimEnd('\\'),StringComparison.OrdinalIgnoreCase)){
                            string folderPath=SheetLibrary.Project.Root;
                            foreach(var component in dir.Split('\\')){
                                folderPath=Path.Combine(folderPath,component);
                                var folder=nodes[component];
                                if(folder==null){
                                    folder=Node(nodes,component,ProjectIcon.Folder);folder.Name=component;
                                    folders.Add(folder,folderPath);
                                }
                                nodes=folder.Nodes;
                            }
                        }
                        var dwg=Node(nodes,Path.GetFileName(path)+(mode.SelectedIndex==1?"  · "+dir:""),ProjectIcon.Drawing,path);
                        foreach(var p in groups[path])AddPage(dwg.Nodes,p);
                    }
                }
                StyleRows();
                int previous=expandTo;
                ExpandTo(search==""?expandTo:(int)ProjectIcon.Number);
                expandTo=previous;
                if(restore){
                    var rows=new Dictionary<string,TreeNode>(StringComparer.OrdinalIgnoreCase);
                    foreach(var n in Rows(tree.Nodes)){
                        string key=RowKey(n);
                        rows[key]=n;
                        if(search==""&&expanded.TryGetValue(key,out var open)){
                            if(open)n.Expand();else n.Collapse(true);
                        }
                    }
                    rows.TryGetValue(selection,out var selected);
                    rows.TryGetValue(rangeStart,out var start);
                    tree.RestoreRows(highlights.Where(rows.ContainsKey).Select(key=>rows[key]),start,selected);
                    foreach(var anchor in anchors)if(rows.TryGetValue(anchor,out var top)){
                        tree.TopNode=top;break;
                    }
                }
                Count();
            }
            finally{tree.EndUpdate();changing=false;}
        }
        internal static System.Diagnostics.ProcessStartInfo FileLocation(string file)
        {
            var path=Path.GetFullPath(file);
            if(!File.Exists(path))throw new FileNotFoundException("找不到图纸，请刷新工程。\n"+path);
            return new System.Diagnostics.ProcessStartInfo(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"),
                "/select,\""+path+"\""){UseShellExecute=false};
        }
        internal ContextMenuStrip MenuFor(TreeNode n)
        {
            void MaskItem(ContextMenuStrip list,string path)
            {
                bool direct=SheetLibrary.Project.DirectMask(path);
                if(!direct&&SheetLibrary.Project.Masked(path)){
                    list.Items.Add("已由上级文件夹屏蔽").Enabled=false;
                    return;
                }
                list.Items.Add(direct?"取消屏蔽":"屏蔽校验与出图",null,(s,e)=>Safe(()=>
                    SheetLibrary.ChangeMask(path,!direct,persistMask)));
            }
            if(folders.TryGetValue(n,out var folder)){
                var actions=new ContextMenuStrip();MaskItem(actions,folder);return actions;
            }
            if(n.Tag is string file){
                var files=new ContextMenuStrip();
                files.Items.Add("打开",null,(s,e)=>Safe(()=>Go(n)));
                files.Items.Add("刷新",null,(s,e)=>Safe(()=>{
                    try{UseWaitCursor=true;SheetLibrary.RefreshFile(file);}
                    finally{UseWaitCursor=false;}
                }));
                files.Items.Add("打开所在位置",null,(s,e)=>Safe(()=>{
                    using(System.Diagnostics.Process.Start(FileLocation(file))){}
                }));
                MaskItem(files,file);
                return files;
            }
            var page=n.Parent?.Tag as SheetPage;
            if(!(n.Tag is SheetDetail detail)||!IndexDialog.CanIndex(page,detail))return null;
            var menu=new ContextMenuStrip();
            foreach(int i in Enumerable.Range(0,IndexDialog.Names.Length))
                menu.Items.Add(IndexDialog.Names[i],null,(s,e)=>Safe(()=>IndexDialog.Start(page,detail,i)));
            return menu;
        }
        internal static System.Diagnostics.ProcessStartInfo OpenFolder(string path)
        {
            if(!Directory.Exists(path))throw new DirectoryNotFoundException("找不到文件夹，请刷新工程。");
            return new System.Diagnostics.ProcessStartInfo(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"),
                "\""+path+"\""){UseShellExecute=false};
        }
        void Go(TreeNode n)
        {
            if(folders.TryGetValue(n,out var folder)){
                using(System.Diagnostics.Process.Start(OpenFolder(folder))){}
                return;
            }
            target=Page(n)??(n.Tag is string file?new SheetPage{File=file}:null);part=n.Tag as SheetDetail;
            if(target!=null)SheetUi.Queue("LANDCAD_SHEETLOCATE");
        }
        internal static void Locate(bool redraw=false)
        {
            if(target==null)return;
            var dm=Cad.DocumentManager;var doc=SheetLibrary.Find(target.File)??dm.Open(target.File,false);
            dm.MdiActiveDocument=doc;
            using(doc.LockDocument()){
                if(target.Space!="")LayoutManager.Current.CurrentLayout=target.Space;
                if(target.Valid)
                {
                    // A layout can still have model space active inside a floating viewport.
                    if(!doc.Database.TileMode&&Convert.ToInt32(Cad.GetSystemVariable("CVPORT"))>1)
                        doc.Editor.SwitchToPaperSpace();
                    var box=new Extents3d();
                    foreach(var c in target.Corners)box.AddPoint(c);
                    if(part!=null){double r=target.W*.07;box=new Extents3d(new Point3d(part.X-r,part.Y-r,0),new Point3d(part.X+r,part.Y+r,0));}
                    markers?.Dispose();markers=new BlockFindMarkers();
                    markers.Locate(doc.Editor,new[]{box},part==null?target.Corners:null);
                    var t=new Timer{Interval=2100};var now=markers;t.Tick+=(s,e)=>{t.Dispose();if(now==markers){markers.Dispose();markers=null;}};t.Start();
                }
            }
            if(redraw)doc.SendStringToExecute("LANDCAD_REFRAMEPOINTS\n",true,false,false);
        }
        internal static void Frame(Document doc,bool replace)
        {
            if(!replace&&SheetLibrary.Project.Root==""&&File.Exists(doc.Name)){
                SheetLibrary.Open(Path.GetDirectoryName(doc.Name),false);
            }
            var ed=doc.Editor;var a=ed.GetPoint("\n指定外框第一角点: ");if(a.Status!=Autodesk.AutoCAD.EditorInput.PromptStatus.OK)return;
            var b=ed.GetCorner("\n指定对角点: ",a.Value);if(b.Status!=Autodesk.AutoCAD.EditorInput.PromptStatus.OK)return;
            var p=replace?SheetLibrary.Json.Deserialize<SheetPage>(SheetLibrary.Json.Serialize(target)):
                new SheetPage{File=doc.Name,Space=LayoutManager.Current.CurrentLayout,Model=doc.Database.TileMode,Frame="@manual"+Guid.NewGuid().ToString("N")};
            if(p.File!=doc.Name||p.Space!=LayoutManager.Current.CurrentLayout)return;
            var ucs=ed.CurrentUserCoordinateSystem;
            var start=new Point3d(Math.Min(a.Value.X,b.Value.X),Math.Min(a.Value.Y,b.Value.Y),0).TransformBy(ucs);
            p.X=start.X;p.Y=start.Y;p.Angle=ucs.CoordinateSystem3d.Xaxis.AngleOnPlane(new Plane(Point3d.Origin,Vector3d.ZAxis));
            p.W=Math.Abs(b.Value.X-a.Value.X);p.H=Math.Abs(b.Value.Y-a.Value.Y);
            if(!p.Valid)return;
            p.Manual=true;p.Evidence="人工框选";if(!replace)p.Size(1);
            Correct(p);
        }
        static void Correct(SheetPage p)
        {
            using(var f=new Form())
            {
                SheetUi.Init(f,"校正图纸与子图",665,388);
                var grid=new DataGridView{Dock=DockStyle.Fill,BackgroundColor=Color.White,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill};
                foreach(var name in new[]{"子图编号","局部图名","比例","定位 X","定位 Y"})grid.Columns.Add(name,name);
                foreach(var d in p.Details)grid.Rows.Add(d.Number,d.Name,d.Scale,d.X,d.Y);
                var fields=new[]{p.Number,p.Title,p.Scale,p.Paper,p.WidthMm.ToString(),p.HeightMm.ToString()}.Select(s=>new TextBox{Width=102,Text=s,Margin=new Padding(2,5,4,0)}).ToArray();
                fields[1].Width=210;
                f.Controls.Add(grid);
                f.Controls.Add(SheetUi.Bar(SheetUi.Caption("图幅"),fields[3],SheetUi.Caption("纸宽 mm"),fields[4],SheetUi.Caption("纸高 mm"),fields[5]));
                f.Controls.Add(SheetUi.Bar(SheetUi.Caption("图号"),fields[0],SheetUi.Caption("图名"),fields[1],SheetUi.Caption("比例"),fields[2]));
                var bar=SheetUi.Bar(SheetUi.Caption("下表可手工配对，删除行可解除关联。"),SheetUi.Button("确认校正",()=>{
                    grid.EndEdit();var v=fields.Select(t=>t.Text.Trim()).ToArray();
                    double width=double.Parse(v[4]),height=double.Parse(v[5]);if(!(width>0&&height>0))throw new InvalidOperationException("纸张尺寸应为正数。");
                    var details=grid.Rows.Cast<DataGridViewRow>().Where(r=>!r.IsNewRow).Select(r=>new SheetDetail{Number=Convert.ToString(r.Cells[0].Value),Name=Convert.ToString(r.Cells[1].Value),Scale=Convert.ToString(r.Cells[2].Value),X=Convert.ToDouble(r.Cells[3].Value),Y=Convert.ToDouble(r.Cells[4].Value),Source="人工配对"}).ToList();
                    p.Number=v[0];p.Title=v[1];p.Scale=v[2];p.Paper=v[3];p.WidthMm=width;p.HeightMm=height;p.Details=details;
                    p.Warning="";p.Evidence="人工确认";int existing=SheetLibrary.Pages.FindIndex(a=>a.Key==p.Key);if(existing<0)SheetLibrary.Pages.Add(p);else SheetLibrary.Pages[existing]=p;SheetLibrary.Remember(p);f.Close();
                },90,true),SheetUi.Button("取消",()=>f.Close()));bar.Dock=DockStyle.Bottom;f.Controls.Add(bar);f.ShowDialog();
            }
        }
    }
    public sealed partial class Commands
    {
        [CommandMethod("LANDCAD_PROJECT")]public void ProjectSheets()=>Run((d,b,e)=>SheetPanel.ShowProject(),false);
        [CommandMethod("LANDCAD_SHEETLOCATE",CommandFlags.Session)]public void SheetLocate()=>Run((d,b,e)=>SheetPanel.Locate(),false);
        [CommandMethod("LANDCAD_REFRAME",CommandFlags.Session)]public void SheetReframe()=>Run((d,b,e)=>SheetPanel.Locate(true),false);
        [CommandMethod("LANDCAD_REFRAMEPOINTS")]public void SheetReplace()=>Run((d,b,e)=>SheetPanel.Frame(d,true),false);
        [CommandMethod("LANDCAD_SHEETFRAME")]public void SheetFrame()=>Run((d,b,e)=>SheetPanel.Frame(d,false),false);
    }
}
