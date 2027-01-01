using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using Document = Autodesk.AutoCAD.ApplicationServices.Document;
using DocEvent = Autodesk.AutoCAD.ApplicationServices.DocumentCollectionEventArgs;
using CadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace CadPlugins.LandscapeCad
{
    internal static class MaterialInk
    {
        private static readonly Color[] palette=new Color[256];
        internal static Color Background(short index)
        {
            if(index<1||index>255)return Color.Empty;
            if(palette[index].IsEmpty)palette[index]=SettingsForm.IndexColor(index);
            return palette[index];
        }

        internal static Color Foreground(Color background)
        {
            if(background.IsEmpty)return Color.Black;
            double Linear(byte channel)
            {
                double c=channel/255d;
                return c<=0.04045?c/12.92:Math.Pow((c+0.055)/1.055,2.4);
            }
            double luminance=0.2126*Linear(background.R)+0.7152*Linear(background.G)+0.0722*Linear(background.B);
            // Choose the higher contrast ratio against the actual ACI background.
            return 1.05/(luminance+0.05) > (luminance+0.05)/0.05 ? Color.White : Color.Black;
        }

        internal static void Draw(Graphics g,string text,Font font,Rectangle area,Color background)
        {
            if(string.IsNullOrEmpty(text)||area.Width<=0)return;
            const TextFormatFlags flags=TextFormatFlags.NoPadding|TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine|
                TextFormatFlags.EndEllipsis|TextFormatFlags.VerticalCenter|TextFormatFlags.PreserveGraphicsClipping;
            g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.SingleBitPerPixelGridFit;
            TextRenderer.DrawText(g,text,font,area,Foreground(background),flags);
        }
    }

    // Modeless tool window. Only CAD commands write to the active drawing.
    internal sealed class MaterialPicker : Form
    {
        private static MaterialPicker current;
        private static Rectangle? previousBounds;
        private readonly Document document;
        private MaterialBook book;
        private readonly Color teal=Color.FromArgb(11,104,102),
            selected=Color.FromArgb(205,235,232);
        private readonly TextBox search=new TextBox{Name="Search",AccessibleName="搜索物料"};
        private readonly ComboBox category=new ComboBox{Name="Category",AccessibleName="物料分类",
            DropDownStyle=ComboBoxStyle.DropDownList,DropDownWidth=160};
        private readonly ListBox families=new ListBox{Name="Families",AccessibleName="品种"};
        private readonly Panel familyTitle=new Panel{BackColor=Color.FromArgb(232,241,241)};
        private readonly ComboBox layout=new ComboBox{Name="Layout",DropDownStyle=ComboBoxStyle.DropDownList};
        private readonly CheckBox diagonal=new CheckBox{Name="Diagonal",Text="45°引线"};
        private readonly ToolTip tips=new ToolTip();
        private readonly ContextMenuStrip variants=new ContextMenuStrip{Name="Variants",ShowImageMargin=false,
            ShowCheckMargin=false,ShowItemToolTips=false,Padding=new Padding(1)};
        private bool loading;
        internal int LayoutIndex=>layout.SelectedIndex;
        internal bool Diagonal=>diagonal.Checked;
        internal MaterialVariant Selected {get;private set;}
        internal static MaterialPicker Active(Document doc) =>
            current!=null && !current.IsDisposed && current.document==doc && current.Visible ? current : null;

        internal static void Open(Document doc,MaterialBook data)
        {
            if(Active(doc)!=null) { current.Activate();return; }
            current?.Close();
            var picker=new MaterialPicker(doc);
            current=picker;
            try
            {
                picker.Reload(data);
                CadApp.ShowModelessDialog(picker);
            }
            catch
            {
                current=null;
                picker.Dispose();
                throw;
            }
        }

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hwnd,out NativeRect rect);
        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect {public int Left,Top,Right,Bottom;}

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if(CadHost.Console)return;
            CadApp.DocumentManager.DocumentActivated+=DocumentChanged;
            CadApp.DocumentManager.DocumentToBeDestroyed+=DocumentClosing;
            var work=Screen.FromHandle(document.Window.Handle).WorkingArea;
            var origin=work.Location;
            if(GetWindowRect(document.Window.Handle,out var view))
                origin=new Point(view.Left,view.Top);
            if(previousBounds.HasValue && Screen.AllScreens.Any(s=>s.WorkingArea.Contains(previousBounds.Value)))
                Bounds=previousBounds.Value;
            else
            {
                Height=Math.Min(Height,work.Height);
                Location=new Point(Math.Max(work.Left,Math.Min(origin.X+12,work.Right-Width)),
                    Math.Max(work.Top,Math.Min(origin.Y+12,work.Bottom-Height)));
            }
        }
        private void DocumentChanged(object sender,DocEvent e) { if(document!=e.Document) Close(); }
        private void DocumentClosing(object sender,DocEvent e) { if(document==e.Document) Close(); }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            previousBounds=Bounds;
            CadApp.DocumentManager.DocumentActivated-=DocumentChanged;
            CadApp.DocumentManager.DocumentToBeDestroyed-=DocumentClosing;
            if(current==this) current=null;
            base.OnFormClosed(e);
        }

        internal MaterialPicker(Document doc)
        {
            document=doc;
            Text="物料标注";
            FormBorderStyle=FormBorderStyle.SizableToolWindow;
            StartPosition=FormStartPosition.Manual;
            MaximizeBox=MinimizeBox=ShowInTaskbar=false;
            ClientSize=new Size(222,485);
            MinimumSize=new Size(216,368);
            KeyPreview=true;
            KeyDown+=(s,e)=>{
                if(e.KeyCode!=Keys.Escape || category.DroppedDown || layout.DroppedDown || variants.Visible) return;
                e.SuppressKeyPress=true;
                Close();
            };
            Font=new Font("SimSun",9F);
            ForeColor=Color.Black;
            BackColor=Color.White;
            AutoScroll=true;
            AutoScaleMode=AutoScaleMode.Dpi;
            AutoScaleDimensions=new SizeF(96,96);
            var stack=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,Padding=new Padding(7,6,7,6),
                MinimumSize=new Size(0,305)};
            stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            Controls.Add(stack);
            void Row(Control c,int height,bool flexible=false)
            {
                c.Dock=DockStyle.Fill;
                c.Margin=new Padding(1,2,1,2);
                stack.RowStyles.Add(new RowStyle(flexible?SizeType.Percent:SizeType.Absolute,height));
                stack.Controls.Add(c,0,stack.RowCount++);
            }
            TableLayoutPanel Pair(Control left,Control right,int first)
            {
                var p=new TableLayoutPanel{ColumnCount=2,RowCount=1};
                p.ColumnStyles.Add(first==0?new ColumnStyle(SizeType.Percent,50):new ColumnStyle(SizeType.Absolute,first));
                p.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
                left.Dock=right.Dock=DockStyle.Fill;
                p.Controls.Add(left,0,0);p.Controls.Add(right,1,0);
                return p;
            }
            familyTitle.Paint+=(s,e)=>DrawColumns(e.Graphics,familyTitle.ClientRectangle,null);
            familyTitle.Resize+=(s,e)=>familyTitle.Invalidate();
            families.Resize+=(s,e)=>{families.Invalidate(); familyTitle.Invalidate();};
            families.IntegralHeight=false;
            families.BorderStyle=BorderStyle.None;
            families.DrawMode=DrawMode.OwnerDrawFixed;
            families.ItemHeight=Font.Height+9;
            families.DrawItem+=DrawRow;
            variants.Font=Font;
            variants.Closed+=(s,e)=>{
                if(e.CloseReason==ToolStripDropDownCloseReason.ItemClicked || loading || Selected==null) return;
                // Dismissing the menu keeps the confirmed specification and its highlight together.
                for(int i=0;i<families.Items.Count;i++)
                    if(((MaterialVariant[])families.Items[i]).Contains(Selected))
                    { families.SelectedIndex=i; break; }
            };
            var manage=new Button{Name="Manage",Text="物料管理库",FlatStyle=FlatStyle.Flat,
                ForeColor=Color.Black,BackColor=Color.White,UseVisualStyleBackColor=false};
            manage.FlatAppearance.BorderColor=Color.FromArgb(196,215,216);
            manage.Click+=(s,e)=>Send("LANDCAD_MATERIALS");
            Row(manage,34);
            var filters=new TableLayoutPanel{ColumnCount=3,RowCount=1};
            filters.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,86));
            filters.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,40));
            filters.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            category.Dock=search.Dock=DockStyle.Fill;
            category.Margin=search.Margin=new Padding(0,2,0,0);
            filters.Controls.Add(category,0,0);
            filters.Controls.Add(new Label{Text="搜索",Name="SearchCaption",TextAlign=ContentAlignment.MiddleCenter,
                ForeColor=Color.Black,Margin=Padding.Empty,Dock=DockStyle.Fill},1,0);
            filters.Controls.Add(search,2,0);
            Row(filters,32);
            Row(familyTitle,28);
            Row(families,100,true);
            layout.Items.AddRange(new object[]{"前规格后名称","上规格下名称","上名称下规格"});
            Row(Pair(new Label{Text="排布",TextAlign=ContentAlignment.MiddleLeft},layout,42),32);
            Row(diagonal,26);
            tips.SetToolTip(diagonal,"将第一段引线限制在视图的四个 45° 方向，文字引线保持水平");
            families.MouseClick+=(s,e)=>{
                if(e.Button==MouseButtons.Left) OpenVariants(families.IndexFromPoint(e.Location));
            };
            families.KeyDown+=(s,e)=>{
                if(e.KeyCode!=Keys.Enter && e.KeyCode!=Keys.Right) return;
                e.SuppressKeyPress=true;
                OpenVariants(families.SelectedIndex);
            };
            families.MouseMove+=(s,e)=>{
                int i=families.IndexFromPoint(e.Location);
                var m=i<0?null:((MaterialVariant[])families.Items[i])[0];
                var hint=m?.Description??"";
                if(tips.GetToolTip(families)!=hint) tips.SetToolTip(families,hint);
            };
            search.TextChanged+=(s,e)=>{if(!loading) Filter(Selected?.Id);};
            category.SelectedIndexChanged+=(s,e)=>{if(!loading) Filter(Selected?.Id);};
        }

        private void Send(string command)
        {
            var doc=document;
            if(doc==null || doc!=CadApp.DocumentManager.MdiActiveDocument) return;
            try
            {
                doc.Window.Focus();
                if(!string.IsNullOrEmpty(doc.CommandInProgress))
                {
                    if(command!="LANDCAD_PLACEMATERIAL" || doc.CommandInProgress!="LANDCAD_PLACEMATERIAL")
                        doc.Editor.WriteMessage("\n请先结束当前命令。");
                    return;
                }
                doc.SendStringToExecute(command+"\n",true,false,false);
            }
            catch(Autodesk.AutoCAD.Runtime.Exception ex){doc.Editor.WriteMessage("\n"+ex.Message);}
        }

        internal void Reload(MaterialBook data)
        {
            book=data;
            loading=true;
            variants.Close();
            category.Items.Clear();
            category.Items.Add("全部分类");
            category.Items.AddRange(book.Rows.Select(v=>v.Type).Distinct().Cast<object>().ToArray());
            category.SelectedIndex=0;
            search.Clear();
            layout.SelectedIndex=Math.Max(0,Math.Min(2,book.Layout));
            loading=false;
            Filter(book.LastId);
        }

        private void Filter(string id)
        {
            variants.Close();
            families.BeginUpdate();
            families.Items.Clear();
            int chosen=0;
            foreach(var rows in book.Families(category.SelectedIndex>0?category.Text:null,search.Text))
            {
                int index=families.Items.Add(rows);
                if(rows.Any(r=>r.Id==id)) chosen=index;
            }
            if(families.Items.Count>0) families.SelectedIndex=chosen;
            families.EndUpdate();
            familyTitle.Invalidate();
            tips.SetToolTip(familyTitle,"物料品种  "+families.Items.Count);
            var group=families.SelectedItem as MaterialVariant[];
            Selected=group?.FirstOrDefault(r=>r.Id==id)??group?.FirstOrDefault();
            families.Invalidate();
        }

        // Use the whole row for text. Default menu items reserve both icon and submenu gutters.
        private sealed class SpecItem : ToolStripMenuItem
        {
            public override Size GetPreferredSize(Size constraint) =>
                new Size(TextRenderer.MeasureText(Text,Font,Size.Empty,TextFormatFlags.NoPrefix|TextFormatFlags.NoPadding).Width+18,Font.Height+10);
            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.Clear(Selected?Color.FromArgb(205,235,232):Checked?Color.FromArgb(234,244,241):Color.White);
                MaterialInk.Draw(e.Graphics,Text,Font,new Rectangle(7,0,Width-12,Height),Color.Empty);
            }
        }

        internal ContextMenuStrip PrepareVariants(int index)
        {
            families.SelectedIndex=index;
            var rows=(MaterialVariant[])families.Items[index];
            tips.Hide(families);
            variants.AutoSize=true;
            foreach(var item in variants.Items.Cast<ToolStripItem>().ToArray()) item.Dispose();
            foreach(var row in rows)
            {
                var option=new SpecItem{Text=row.SpecCaption,Tag=row,Checked=row.Id==Selected?.Id,
                    Margin=Padding.Empty,Padding=Padding.Empty};
                option.Click+=(s,e)=>{
                    Selected=row;
                    families.Invalidate();
                    // Return focus to the drawing after the menu has released mouse capture.
                    BeginInvoke(new Action(()=>{if(Active(document)==this) Send("LANDCAD_PLACEMATERIAL");}));
                };
                variants.Items.Add(option);
            }
            int width=variants.Items.Cast<ToolStripItem>().Max(i=>i.GetPreferredSize(Size.Empty).Width);
            foreach(ToolStripItem option in variants.Items)
            {
                option.AutoSize=false;
                option.Size=new Size(width,Font.Height+10);
            }
            var size=variants.GetPreferredSize(Size.Empty);
            // ContextMenuStrip otherwise adds a reserved submenu arrow column to the right.
            variants.AutoSize=false;
            variants.Size=new Size(width+variants.Padding.Horizontal,size.Height);
            return variants;
        }

        private void OpenVariants(int index)
        {
            if(index<0 || index>=families.Items.Count)return;
            PrepareVariants(index);
            var anchor=families.PointToScreen(families.GetItemRectangle(index).Location);
            var area=Screen.FromPoint(anchor).WorkingArea;
            var size=variants.Size=new Size(Math.Min(area.Width,variants.Width),Math.Min(area.Height,variants.Height));
            int x=Right+2;
            if(x+size.Width>area.Right) x=Left-size.Width-2;
            variants.Show(new Point(Math.Max(area.Left,x),Math.Max(area.Top,Math.Min(anchor.Y,area.Bottom-size.Height))));
        }

        private void DrawRow(object sender,DrawItemEventArgs e)
        {
            if(e.Index<0 || e.Index>=families.Items.Count) return;
            var b=e.Bounds;
            var group=(MaterialVariant[])families.Items[e.Index];
            var row=group.Contains(Selected)?Selected:group[0];
            using(var brush=new SolidBrush((e.State&DrawItemState.Selected)!=0?selected:
                e.Index%2==0?Color.FromArgb(243,247,248):Color.White)) e.Graphics.FillRectangle(brush,b);
            DrawColumns(e.Graphics,b,row);
            int y=b.Top+b.Height/2;
            using(var pen=new Pen(teal,1.3f))
                e.Graphics.DrawLines(pen,new[]{new Point(b.Right-12,y-4),new Point(b.Right-8,y),new Point(b.Right-12,y+4)});
        }
        private void DrawColumns(Graphics graphics,Rectangle bounds,MaterialVariant row)
        {
            int width=Math.Max(3,Math.Min(bounds.Width,families.ClientSize.Width)-15);
            int nameWidth=width*40/100;
            int colorWidth=(width-nameWidth)/2;
            void Draw(string text,int left,int span,Color background=default)
            {
                if(!background.IsEmpty)
                    using(var brush=new SolidBrush(background))graphics.FillRectangle(brush,bounds.Left+left,bounds.Top,span,bounds.Height);
                var cell=new Rectangle(bounds.Left+left+4,bounds.Top,Math.Max(1,span-7),bounds.Height);
                MaterialInk.Draw(graphics,text,Font,cell,background);
            }
            Draw(row==null?"名称":row.Name,0,nameWidth);
            Draw(row==null?"颜色":row.Color,nameWidth,colorWidth,row==null?Color.Empty:MaterialInk.Background(row.ColorIndex));
            Draw(row==null?"饰面":row.Finish,nameWidth+colorWidth,width-nameWidth-colorWidth);
            using(var separator=new Pen(Color.FromArgb(217,229,228)))
            {
                int x=bounds.Left+nameWidth;
                graphics.DrawLine(separator,x,bounds.Top+3,x,bounds.Bottom-4);
                graphics.DrawLine(separator,x+colorWidth,bounds.Top+3,x+colorWidth,bounds.Bottom-4);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if(disposing) { loading=true; variants.Dispose(); tips.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
