using System;
using System.Drawing;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Windows;
using Application = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace CadPlugins.LandscapeCad
{
    internal sealed class Sidebar : UserControl
    {
        private readonly MenuPanel menu;
        private readonly List<SidebarButton> headers=new List<SidebarButton>();
        private readonly List<List<Control>> commands=new List<List<Control>>();
        // Buffer the child windows together. A double-buffered individual button
        // cannot hide the erased areas left behind when its neighbours move.
        private sealed class MenuPanel : Panel
        {
            private readonly List<Control> order=new List<Control>();
            protected override CreateParams CreateParams
            {
                get { var cp=base.CreateParams;cp.ExStyle|=0x02000000;return cp; } // WS_EX_COMPOSITED
            }
            internal MenuPanel(){DoubleBuffered=true;}

            // DockStyle.Top lays out in reverse child index order. Preserve the
            // catalog sequence even if showing a child changes its native Z-order.
            internal void AddRow(Control row)
            {
                row.TabIndex=order.Count;
                order.Add(row);
                Controls.Add(row);
            }

            protected override void OnLayout(LayoutEventArgs e)
            {
                if(!Disposing && order!=null && Controls.Count==order.Count)
                {
                    for(int i=0;i<order.Count;i++)
                    {
                        var expected=order[order.Count-1-i];
                        if(Controls[i]!=expected)Controls.SetChildIndex(expected,i);
                    }
                }
                base.OnLayout(e);
            }
        }
        private readonly ToolTip tips = new ToolTip();
        internal const int DefaultWidth = 115;
        private int pendingLayouts;
        // Keep the desktop-only DockSides value type out of the control's instance layout.
        private int previousDock;
        internal static int Scaled(int value,int dpi) => (int)Math.Round(value*dpi/96d);
        private readonly Font bodyFont, smallFont, narrowFont;
        private int expanded = 1;
        private static PaletteSet palette;
        private static Sidebar control;

        internal int TargetClientWidth
        {
            get
            {
                // Pass the actual device context. The context-free .NET Framework
                // overload includes glyph padding, even when NoPadding is requested.
                using(var dc=CreateGraphics())
                {
                    int Measure(string text)=>TextRenderer.MeasureText(dc,text,bodyFont,Size.Empty,
                        TextFormatFlags.NoPrefix|TextFormatFlags.NoPadding|TextFormatFlags.SingleLine).Width;
                    var longest=Entries.SelectMany(section=>section).Max(item=>Measure(item.Text));
                    return SidebarButton.PreferredMenuWidth(longest,Measure("图"),DeviceDpi);
                }
            }
        }

        private static readonly string[] Sections =
        {
            "设置", "乔木灌木", "灌木地被", "景观图库", "铺装填充", "工具", "管理出图"
        };

        private static readonly (string Text, string Command) Separator = ("", "");

        private static readonly (string Text, string Command)[][] Entries =
        {
            new[] { ("系统设置", "LANDCAD_SYSTEM"), ("绘图设置", "LANDCAD_DRAWSET"), ("出图比例", "LANDCAD_SCALE"),
                ("图层管理", "LANDCAD_LAYERS") },
            new[] { ("图块设置", "LANDCAD_BLOCKSET"), Separator,
                ("布置图例", "LANDCAD_LEGEND"), ("沿线阵列", "LANDCAD_ALONG"), Separator,
                ("苗木标注", "LANDCAD_POINTLABEL"), ("折线标注", "LANDCAD_CHAINLABEL"),
                ("弧线标注", "LANDCAD_ARCLABEL"), ("框选标注", "LANDCAD_BOXLABEL"), Separator,
                ("批量替换", "LANDCAD_REPLACE"), ("更改基点", "LANDCAD_BLOCKBASE"), ("查找图块", "LANDCAD_FINDBLOCK"), Separator,
                ("乔灌标注检查", "LANDCAD_CHECKPOINTLABEL"), Separator,
                ("乔灌统计表", "LANDCAD_POINTTABLE"), ("统计表EXCEL", "LANDCAD_POINTEXCEL"), ("更新表格", "LANDCAD_REFRESHPOINTTABLE"), Separator,
                ("乔灌占比表", "LANDCAD_PLANTRATIO"), Separator, ("导出坐标", "LANDCAD_EXPORTCOORD"), ("导入坐标", "LANDCAD_IMPORTCOORD") },
            new[] { ("地被设置", "LANDCAD_GROUNDMANAGER"), ("地被名称标注", "LANDCAD_GROUNDNAME"), ("封闭面积标注", "LANDCAD_CLOSEDAREA"),
                ("提取选择区域", "LANDCAD_EXTRACTBEDS"), ("地被面积标注", "LANDCAD_GROUNDAREA"),
                ("批量面积标注", "LANDCAD_BATCHAREA"), ("地被刷", "LANDCAD_GROUNDBRUSH"), Separator,
                ("地被标注检查", "LANDCAD_CHECKAREALABEL"), ("清除临时边界", "LANDCAD_CLEAN"), Separator,
                ("标注长度", "LANDCAD_GROUNDLENGTH"), Separator,
                ("面积统计表", "LANDCAD_AREATABLE"), ("面积表Excel", "LANDCAD_AREAEXCEL"), ("更新面积表", "LANDCAD_REFRESHAREATABLE"), ("查找标注", "LANDCAD_FINDGROUND") },
            new[] { ("插入图库块", "LANDCAD_LIBRARY") },
            new[] { ("物料标注", "LANDCAD_MATERIAL"), ("物料表", "LANDCAD_PAVETABLE"), Separator,
                ("超级填充", "LANDCAD_PAVE"), ("超级放样", "LANDCAD_PAVELOFT"), ("波打线", "LANDCAD_BORDER"), ("线图案", "LANDCAD_LINEPATTERN"), Separator,
                ("填充加洞", "LANDCAD_ADDHOLE"), ("填充补洞", "LANDCAD_PATCHHOLE"), ("超级修剪", "LANDCAD_SUPERTRIM") },
            new[] { ("方格网", "LANDCAD_GRID"), ("适图网格", "LANDCAD_FITGRID"),
                ("网格标注", "LANDCAD_GRIDLABEL"), ("更新标注", "LANDCAD_UPDATEGRIDLABEL"), Separator,
                ("实时坡度", "H2SLOPE"), ("标注设置", "H2SPSET"), ("同步比例", "H2SPSCALE"),
                ("检查关联", "H2SPCHECK"), ("解除关联", "H2SPDETACH"), Separator,
                ("图层控制", "QLAY"), Separator, ("快速建块", "BB"), ("块唯一化", "MBU"), Separator,
                ("导入SVG", "SVGIMPORT"), Separator,
                ("输入状态", "IMESTATUS"), ("自动切换", "ImeAction") },
            new[] { ("工程管理", "LANDCAD_PROJECT"), ("图纸目录", "LANDCAD_DIRECTORY"), ("批量打印", "LANDCAD_BATCHPLOT") }
        };

        internal static IEnumerable<(string Category, string Text, string Command)> ShortcutCommands
        {
            get
            {
                yield return ("设置","打开景观施工图","LANDSCAPECAD");
                foreach(var item in Entries.SelectMany((group,i)=>group.Select(e=>(Sections[i],e.Text,e.Command))))
                    if(item.Command.Length!=0 && item.Command!="ImeAction") yield return item;
                yield return ("乔木灌木","合并苗木表","LANDCAD_TABLE");
                yield return ("工具","编辑坡度","H2SPEDIT");
                yield return ("工具","移动坡度","H2SPMOVE");
                yield return ("工具","自动切换","IMEON");
                yield return ("工具","关闭切换","IMEOFF");
                yield return ("工具","输入法诊断","IMEDEBUG");
                yield return ("设置","H2C快捷键","H2CKEY");
            }
        }

        private Sidebar()
        {
            BackColor = Color.White;
            // SimSun has native 12-pixel Chinese glyphs at the standard 96 dpi.
            Font = bodyFont = new Font("SimSun", 9F);
            smallFont = new Font(Font.FontFamily, 8.25F);
            narrowFont = new Font(Font.FontFamily, 7.5F);
            menu = new MenuPanel { Dock = DockStyle.Fill, AutoScroll = true };
            Controls.Add(menu);
            BuildMenu();
        }

        internal static void OpenOnStartup()
        {
            // An explicit LANDSCAPECAD during startup takes priority, even if closed again.
            if (palette == null) Open();
        }

        internal static void Open()
        {
            if (palette == null)
            {
                var bar = new Sidebar();
                var host = new PaletteSet("景观 " + PluginUpdates.Current, new Guid("59C206FB-100B-4D8A-B5D7-A39F87B918EF"))
                {
                    Style = PaletteSetStyles.ShowCloseButton | PaletteSetStyles.ShowAutoHideButton,
                    DockEnabled = DockSides.Left | DockSides.Right,
                    KeepFocus = false,
                    MinimumSize = new Size(87, 180),
                    Size = new Size(DefaultWidth, 585)
                };
                host.Add("景观", bar);
                control=bar;
                palette=host;
                bar.SizeChanged += bar.CheckDock;
                bar.DpiChangedAfterParent += (s,e)=>bar.QueueFit();
                bar.Disposed += (s,e)=>Application.Idle-=bar.FitWhenReady;
            }
            palette.Visible = true;
            control.QueueFit();
        }

        private void CheckDock(object sender,EventArgs args)
        {
            if(palette!=null && (int)palette.Dock!=previousDock) QueueFit();
        }

        private void QueueFit()
        {
            previousDock=(int)palette.Dock;
            pendingLayouts=3;
            Application.Idle-=FitWhenReady;
            Application.Idle+=FitWhenReady;
        }

        // Let AutoCAD finish restoring the saved dock site before measuring its
        // actual client area. Stop after layout settles so manual resizing still works.
        private void FitWhenReady(object sender,EventArgs args)
        {
            // The dock frame can still report Visible=false while its client
            // is already laid out (including during startup and re-docking).
            if(--pendingLayouts<=0 || IsDisposed) Application.Idle-=FitWhenReady;
            if(IsDisposed || !Visible || !IsHandleCreated || Width<=0)return;
            try
            {
                if(palette.RolledUp)return;
                int target=TargetClientWidth;
                int delta=target-Width;
                if(Math.Abs(delta)<=1)return;
                var outer=palette.Size;
                int border=Math.Max(0,Math.Min(outer.Width-Width,Scaled(40,DeviceDpi)));
                int width=target+border;
                // AutoCAD can return a combination of dock flags for a vertical dock.
                if((palette.Dock & (DockSides.Left | DockSides.Right))!=0
                    && CadHost.SetVerticalDockWidth(palette,width))return;
                palette.Size=new Size(width,outer.Height);
            }
            catch(System.Exception error)
            {
                Application.Idle-=FitWhenReady;
                Application.DocumentManager.MdiActiveDocument?.Editor.WriteMessage("\n景观菜单宽度调整失败："+error.Message);
            }
        }

        private void BuildMenu()
        {
            menu.SuspendLayout();
            for (var i = 0; i < Sections.Length; i++)
            {
                var index = i;
                var active = expanded == i;
                var title = Row((active ? "− " : "+ ") + Sections[i], i, null, active);
                title.Click += (sender, args) => Toggle(index);
                headers.Add(title);
                menu.AddRow(title);
                var rows=new List<Control>();
                commands.Add(rows);
                foreach (var entry in Entries[i])
                {
                    if (entry.Text.Length == 0)
                    {
                        rows.Add(new Label { Name = "GroupSeparator", AccessibleRole = AccessibleRole.None,
                            Height = 1, Dock = DockStyle.Top, BackColor = Color.FromArgb(190, 204, 196) });
                        continue;
                    }
                    var action = Row(entry.Text, i, entry.Command, false);
                    action.Enabled = entry.Command.Length != 0;
                    if (entry.Command == "ImeAction")
                        ImeAction.Bind(action, tips, command => Execute(action.Text, command));
                    else if (action.Enabled)
                    {
                        action.Click += (sender, args) => Execute(entry.Text, entry.Command);
                        var hint = entry.Command == "LANDCAD_MATERIAL" ? "选择物料和规格、管理物料库或更换区域材料" : entry.Text;
                        tips.SetToolTip(action, H2cTools.Hint(entry.Command, hint) + " · " + entry.Command);
                    }
                    rows.Add(action);
                }
                foreach(var row in rows){row.Visible=active;menu.AddRow(row);}
            }
            menu.ResumeLayout();
        }

        private void Toggle(int index)
        {
            int next=expanded==index?-1:index;
            menu.SuspendLayout();
            try{
                if(expanded>=0){
                    headers[expanded].SetExpanded(false);
                    foreach(var row in commands[expanded])row.Visible=false;
                }
                expanded=next;
                if(next>=0){
                    headers[next].SetExpanded(true);
                    foreach(var row in commands[next])row.Visible=true;
                }
            }
            finally{menu.ResumeLayout(true);}
        }

        private SidebarButton Row(string text, int group, string command, bool active)
        {
            return new SidebarButton(text, group, command, active, Font, smallFont, narrowFont);
        }

        private void Execute(string title, string command)
        {
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            try
            {
                doc.Window.Focus();
                if (!string.IsNullOrEmpty(doc.CommandInProgress))
                {
                    doc.Editor.WriteMessage("\n命令进行中，按 Esc 后重试。");
                    return;
                }
                var input = H2cTools.Input(command);
                doc.SendStringToExecute(input, true, false, input == command + "\n");
            }
            catch (System.Exception error) { doc.Editor.WriteMessage("\n" + error.Message); }
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing)
            {
                tips.Dispose();
                smallFont.Dispose();
                narrowFont.Dispose();
                bodyFont.Dispose();
            }
        }
    }
}
