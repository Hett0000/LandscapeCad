using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace CadPlugins.LandscapeCad
{
    internal sealed class ProjectButton:Button
    {
        bool hover,pressed;
        readonly bool primary;
        internal ProjectIcon? Icon { get; }
        readonly Bitmap glyph;
        internal ProjectButton(string text,Action run,int width,bool primary=false,ProjectIcon? icon=null)
        {
            this.primary=primary;
            Text=text;Width=width;Height=27;FlatStyle=FlatStyle.Flat;
            FlatAppearance.BorderSize=0;
            Icon=icon;
            if(icon.HasValue)glyph=ProjectIcons.Draw(icon.Value,18);
            // Let WinForms paint the actual palette behind the anti-aliased corners.
            // An AutoCAD toolbar parent can itself have a transparent BackColor.
            SetStyle(ControlStyles.SupportsTransparentBackColor|ControlStyles.OptimizedDoubleBuffer,true);
            SetStyle(ControlStyles.Opaque,false);
            UseVisualStyleBackColor=false;
            BackColor=Color.Transparent;
            Click+=(s,e)=>{
                try{run();}
                catch(OperationCanceledException){}
                catch(Exception ex){MessageBox.Show(ex.Message,"工程管理");}
            };
        }
        protected override void Dispose(bool disposing)
        {
            if(disposing)glyph?.Dispose();
            base.Dispose(disposing);
        }
        protected override void OnMouseEnter(EventArgs e){hover=true;base.OnMouseEnter(e);Invalidate();}
        protected override void OnMouseLeave(EventArgs e){hover=pressed=false;base.OnMouseLeave(e);Invalidate();}
        protected override void OnMouseDown(MouseEventArgs e){pressed=true;base.OnMouseDown(e);Invalidate();}
        protected override void OnMouseUp(MouseEventArgs e){pressed=false;base.OnMouseUp(e);Invalidate();}
        protected override void OnPaint(PaintEventArgs e)
        {
            var g=e.Graphics;
            g.SmoothingMode=SmoothingMode.AntiAlias;
            var fill=primary?(hover?Color.FromArgb(0,126,117):SheetUi.Teal):
                pressed?Color.FromArgb(212,231,236):hover?Color.FromArgb(230,244,246):Color.White;
            var border=primary?fill:Focused||hover?SheetUi.Teal:Color.FromArgb(203,216,223);
            using(var path=ProjectIcons.Round(1,1,Width-2,Height-2,7))
            using(var brush=new SolidBrush(fill))
            using(var pen=new Pen(border)){
                g.FillPath(brush,path);
                g.DrawPath(pen,path);
            }
            if(glyph!=null)g.DrawImageUnscaled(glyph,(Width-glyph.Width)/2,(Height-glyph.Height)/2);
            else TextRenderer.DrawText(g,Text,Font,ClientRectangle,!Enabled?SystemColors.GrayText:primary?Color.White:Color.FromArgb(35,66,79),
                TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.NoPadding);
        }
    }

    // Row highlights are independent of the set of sheets sent to a command.
    // Native TVS_CHECKBOXES forces a checkbox on every node, including details.
    internal sealed class ProjectTree:TreeView
    {
        // Native tree tips also expand clipped file labels. Only show explicit issues.
        readonly ToolTip issueTip=new ToolTip{ShowAlways=true,UseAnimation=false,UseFading=false};
        readonly Timer hoverDelay=new Timer{Interval=360};
        TreeNode hovered;
        readonly HashSet<TreeNode> selected=new HashSet<TreeNode>();
        readonly HashSet<TreeNode> blocked=new HashSet<TreeNode>();
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr window,int message,IntPtr mask,IntPtr value);
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            // TVM_SETEXTENDEDSTYLE: buffer the native control, including lines and state icons.
            const int doubleBuffer=0x0004;
            SendMessage(Handle,0x1100+44,(IntPtr)doubleBuffer,(IntPtr)doubleBuffer);
        }
        internal void MarkMask(TreeNode node,string path)
        {
            if(SheetLibrary.Project.DirectMask(path)){
                if(blocked.Add(node))node.Text+="　 ";
            }else if(blocked.Remove(node))node.Text=node.Text.Substring(0,node.Text.Length-2);
        }
        protected override void OnDrawNode(DrawTreeNodeEventArgs e)
        {
            bool masked=blocked.Contains(e.Node);
            bool highlighted=selected.Contains(e.Node);
            if(!masked&&!highlighted){e.DrawDefault=true;return;}
            var g=e.Graphics;
            var bounds=e.Node.Bounds;
            using(var brush=new SolidBrush(highlighted?Color.FromArgb(206,231,249):BackColor))
                g.FillRectangle(brush,bounds);
            var ink=masked?Color.Gray:e.Node.ForeColor.IsEmpty?ForeColor:e.Node.ForeColor;
            TextRenderer.DrawText(g,e.Node.Text.TrimEnd(),Font,bounds,ink,
                TextFormatFlags.Left|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine);
            if(!masked)return;
            int size=Math.Min(bounds.Height-4,Math.Max(10,Font.Height*3/4));
            int x=bounds.Right-size-2,y=bounds.Top+(bounds.Height-size)/2;
            var state=g.Save();
            g.SmoothingMode=SmoothingMode.AntiAlias;
            using(var pen=new Pen(Color.FromArgb(150,155,160),1.35f)){
                g.DrawEllipse(pen,x,y,size,size);
                g.DrawLine(pen,x+size*.15f,y+size*.15f,x+size*.85f,y+size*.85f);
            }
            g.Restore(state);
        }
        internal IEnumerable<TreeNode> SelectedRows=>selected;
        internal TreeNode RangeStart=>anchor;
        internal void RestoreRows(IEnumerable<TreeNode> rows,TreeNode start,TreeNode current)
        {
            selected.UnionWith(rows);
            anchor=start??current;
            SelectedNode=current;
            Invalidate();
        }
        TreeNode anchor;
        internal ProjectTree()
        {
            DrawMode=TreeViewDrawMode.OwnerDrawText;
            hoverDelay.Tick+=(s,e)=>{
                hoverDelay.Stop();
                var point=PointToClient(Cursor.Position);
                if(hovered==null||!Visible||!ClientRectangle.Contains(point)||GetNodeAt(point)!=hovered)return;
                issueTip.Show(hovered.ToolTipText,this,Math.Min(point.X+8,Width/3),hovered.Bounds.Bottom+3,12000);
            };
            MouseLeave+=(s,e)=>HideIssue();
            MouseDown+=(s,e)=>HideIssue();
            VisibleChanged+=(s,e)=>{if(!Visible)HideIssue();};
            Disposed+=(s,e)=>{hoverDelay.Dispose();issueTip.Dispose();};
            var states=new ImageList{ColorDepth=ColorDepth.Depth32Bit,ImageSize=new Size(16,16)};
            for(int i=0;i<3;i++){
                var image=new Bitmap(16,16);
                using(var g=Graphics.FromImage(image))
                using(var outline=ProjectIcons.Round(1.5f,1.5f,13,13,3))
                using(var pen=new Pen(i==0?Color.FromArgb(143,163,177):SheetUi.Teal))
                using(var fill=new SolidBrush(i==0?Color.White:SheetUi.Teal))
                using(var tick=new Pen(Color.White,1.8f)){
                    g.SmoothingMode=SmoothingMode.AntiAlias;
                    g.FillPath(fill,outline);g.DrawPath(pen,outline);
                    if(i==1)g.DrawLines(tick,new[]{new Point(4,8),new Point(7,11),new Point(12,5)});
                    if(i==2)g.DrawLine(tick,4,8,12,8);
                }
                states.Images.Add(image);
            }
            StateImageList=states;
            Disposed+=(s,e)=>states.Dispose();
        }

        internal void ResetRows()
        {
            HideIssue();
            selected.Clear();blocked.Clear();anchor=null;Nodes.Clear();
        }
        internal void HideIssue()
        {
            if(hovered==null)return;
            hovered=null;
            hoverDelay.Stop();
            issueTip.Hide(this);
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var node=e.Button==MouseButtons.None?GetNodeAt(e.Location):null;
            if(node==hovered)return;
            HideIssue();
            if(!string.IsNullOrEmpty(node?.ToolTipText)){
                hovered=node;
                hoverDelay.Start();
            }
        }
        internal void SelectRow(TreeNode node,Keys keys)
        {
            bool ctrl=(keys&Keys.Control)!=0;
            bool range=(keys&Keys.Shift)!=0&&anchor!=null&&anchor.TreeView==this;
            if(!ctrl)selected.Clear();
            if(range){
                var siblings=new List<TreeNode>();
                for(var item=Nodes.Count==0?null:Nodes[0];item!=null;item=item.NextVisibleNode)siblings.Add(item);
                int a=siblings.IndexOf(anchor),b=siblings.IndexOf(node);
                if(a>=0&&b>=0)
                    for(int i=Math.Min(a,b);i<=Math.Max(a,b);i++){
                        var current=siblings[i];
                        if(anchor.ImageIndex!=node.ImageIndex||current.ImageIndex==node.ImageIndex)selected.Add(current);
                    }
                selected.Add(node);
            }else{
                if(ctrl&&selected.Contains(node))selected.Remove(node);
                else selected.Add(node);
                anchor=node;
            }
            SelectedNode=selected.Contains(node)?node:null;
            Invalidate();
        }
        protected override void OnAfterSelect(TreeViewEventArgs e)
        {
            base.OnAfterSelect(e);
            if(e.Action==TreeViewAction.ByKeyboard&&e.Node!=null)
                SelectRow(e.Node,ModifierKeys&Keys.Shift);
        }
        internal IEnumerable<TreeNode> Targets(TreeNode node)
        {
            if(selected.Contains(node))return selected.Where(c=>c.StateImageIndex>=0).ToArray();
            return new[]{node};
        }
        internal void Toggle(TreeNode node)
        {
            if(node==null||node.StateImageIndex<0)return;
            if(!selected.Contains(node))SelectRow(node,Keys.None);
            node.Checked=!node.Checked;
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if(e.KeyCode==Keys.Space){Toggle(SelectedNode);e.SuppressKeyPress=true;return;}
            base.OnKeyDown(e);
        }
        protected override void WndProc(ref Message m)
        {
            // Scroll, wheel, and the custom checkbox click can all move the active row.
            if(m.Msg==0x114||m.Msg==0x115||m.Msg==0x20A||m.Msg==0x201||m.Msg==0x203)HideIssue();
            // Intercept the state glyph before the native tree changes the active row.
            if(m.Msg==0x201||m.Msg==0x203){
                var pos=m.LParam.ToInt64();
                var hit=HitTest((short)pos,(short)(pos>>16));
                if((hit.Location&TreeViewHitTestLocations.StateImage)!=0){
                    Focus();
                    if(m.Msg==0x201)Toggle(hit.Node);
                    return;
                }
                // Native TreeView toggles branches on WM_LBUTTONDBLCLK. Dispatch
                // file/folder activation ourselves, leaving the +/- glyph native.
                if(m.Msg==0x203&&hit.Node!=null&&(hit.Node.ImageIndex==(int)ProjectIcon.Folder||
                    hit.Node.ImageIndex==(int)ProjectIcon.Drawing)&&
                    (hit.Location&(TreeViewHitTestLocations.Image|TreeViewHitTestLocations.Label))!=0){
                    OnNodeMouseDoubleClick(new TreeNodeMouseClickEventArgs(hit.Node,MouseButtons.Left,2,(short)pos,(short)(pos>>16)));
                    return;
                }
                if(m.Msg==0x201&&hit.Node!=null&&(hit.Location&(TreeViewHitTestLocations.Label|
                    TreeViewHitTestLocations.Image|TreeViewHitTestLocations.RightOfLabel))!=0){
                    // Read MK_CONTROL/MK_SHIFT at button-down. The palette host can
                    // consume the modifier before WinForms delivers NodeMouseClick.
                    long flags=m.WParam.ToInt64();
                    var keys=((flags&8)!=0?Keys.Control:Keys.None)|((flags&4)!=0?Keys.Shift:Keys.None);
                    Focus();
                    SelectRow(hit.Node,keys);
                    if(keys!=Keys.None)return;
                }
            }
            base.WndProc(ref m);
        }
    }
}
