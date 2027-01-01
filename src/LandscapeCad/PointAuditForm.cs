using System;
using System.Drawing;
using System.Collections.Generic;
using CheckBoxState=System.Windows.Forms.VisualStyles.CheckBoxState;
using System.Linq;
using System.Windows.Forms;
using Autodesk.AutoCAD.DatabaseServices;
using Document=Autodesk.AutoCAD.ApplicationServices.Document;
using DocEvent=Autodesk.AutoCAD.ApplicationServices.DocumentCollectionEventArgs;
using CadApp=Autodesk.AutoCAD.ApplicationServices.Application;

namespace CadPlugins.LandscapeCad
{
    // Called by the independently loaded H2Slope module. No CAD objects outlive the scan transaction.
    public static class SlopeAuditHost
    {
        public static void Open(Document doc,
            Func<Transaction,(ObjectId Id,string Computed,string Displayed,string Issue,string Detail,bool Update,bool Bind)[]> scan,
            Action<ObjectId[],bool> apply)
        {
            PointAuditForm.ShowAudit(PointAuditForm.ForSlopes(doc,scan,apply));
        }
    }

    internal sealed class PointAuditForm:Form
    {
        private static PointAuditForm current;
        private readonly Document doc;
        private readonly Func<Transaction,AuditItem[]> read;
        internal readonly Action<ObjectId[],bool> SlopeAction;
        internal bool Rebind {get;private set;}
        private sealed class AuditItem
        {
            internal ObjectId Key;
            internal ObjectId[] Targets;
            internal string Name, Actual, Marked, Issue, Detail, Repair;
            internal bool CanUpdate;
        }
        private readonly AuditGrid grid=new AuditGrid();
        private readonly HashSet<ObjectId> checks=new HashSet<ObjectId>();
        private readonly Button update=new Button{Text="更新勾选项"};
        private readonly Button all=new Button{Text="更新全部"};
        private int eligible;
        private bool descending;
        private readonly CheckBox only=new CheckBox{Text="仅看问题",AutoSize=true};
        private readonly Label summary=new Label{AutoSize=true,Anchor=AnchorStyles.Left};
        private readonly Label status=new Label{Dock=DockStyle.Bottom,Height=27,TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true};
        private readonly BlockFindMarkers markers=new BlockFindMarkers();
        private readonly Timer timer=new Timer{Interval=70};
        private AuditItem[] rows;
        internal ObjectId[] Requested {get;private set;}
        internal static PointAuditForm Pending(Document doc)=>current?.doc==doc && current.Requested!=null?current:null;

        internal static void Open(Document doc,ObjectId[] selection,PointAuditRow[] rows)
        {
            AuditItem[] Items(PointAuditRow[] source)=>source.Select(r=>new AuditItem{
                Key=r.Key,Targets=r.Plants.Length>0?r.Plants:new[]{r.Leader},Name=r.Name,
                Actual=r.Plants.Length.ToString(),Marked=r.Marked?.ToString()??"—",Issue=r.Issue,
                Detail=r.ActualText,Repair=r.Missing?"标注":null,CanUpdate=r.CanUpdate
            }).ToArray();
            ShowAudit(new PointAuditForm(doc,Items(rows),tx=>Items(Commands.AuditPoints(doc.Database,tx,selection)),null));
        }

        internal static PointAuditForm ForSlopes(Document doc,
            Func<Transaction,(ObjectId Id,string Computed,string Displayed,string Issue,string Detail,bool Update,bool Bind)[]> scan,
            Action<ObjectId[],bool> apply)
        {
            AuditItem[] Read(Transaction tx)=>scan(tx).Select(r=>new AuditItem{
                Key=r.Id,Targets=new[]{r.Id},Name="坡度 #"+r.Id.Handle,Actual=r.Computed,Marked=r.Displayed,
                Issue=r.Issue,Detail=r.Detail,CanUpdate=r.Update,Repair=r.Bind?"重绑":null
            }).ToArray();
            using(var tx=doc.Database.TransactionManager.StartTransaction())
                return new PointAuditForm(doc,Read(tx),Read,apply);
        }

        internal static void ShowAudit(PointAuditForm form)
        {
            current?.Close();
            current=form;
            CadApp.ShowModelessDialog(form);
        }

        private PointAuditForm(Document doc,AuditItem[] rows,Func<Transaction,AuditItem[]> read,Action<ObjectId[],bool> apply)
        {
            this.doc=doc;this.read=read;this.rows=rows;SlopeAction=apply;
            bool slopes=apply!=null;
            Text=slopes?"坡度关联检查及更新":"乔灌标注检查及更新";
            ClientSize=new Size(slopes?536:470,560);
            MinimumSize=new Size(slopes?512:454,300);
            FormBorderStyle=FormBorderStyle.SizableToolWindow;
            ShowInTaskbar=false;Padding=new Padding(7);
            ManagerGrid.Configure(grid,true);
            grid.ReadOnly=true;
            Shown+=(s,e)=>grid.ResetSelection();
            grid.AllowUserToResizeRows=false;
            grid.Columns.Add(new DataGridViewCheckBoxColumn{Name="Check",HeaderText="",Width=28,Resizable=DataGridViewTriState.False});
            grid.Columns.Add(new DataGridViewTextBoxColumn{Name="Plant",HeaderText=slopes?"坡度标注":"名称",MinimumWidth=80,
                AutoSizeMode=DataGridViewAutoSizeColumnMode.Fill,DefaultCellStyle=new DataGridViewCellStyle{ForeColor=Color.FromArgb(9,96,122)}});
            grid.Columns.Add("Actual",slopes?"计算坡度":"实际数量");
            grid.Columns.Add("Marked",slopes?"标注坡度":"标注数量");
            grid.Columns.Add("Status","检查结果");
            grid.Columns.Add("Action","操作");
            foreach(DataGridViewColumn col in grid.Columns)
            {
                col.SortMode=DataGridViewColumnSortMode.NotSortable;
                if(col.Index>1)
                {
                    col.Width=col.Index==4?(slopes?115:102):col.Index==5?53:slopes?85:64;
                    col.DefaultCellStyle.Alignment=DataGridViewContentAlignment.MiddleCenter;
                }
            }
            var result=grid.Columns["Status"];
            result.SortMode=DataGridViewColumnSortMode.Programmatic;
            result.HeaderCell.ToolTipText="单击切换检查结果排序";
            grid.ColumnHeaderMouseClick+=(s,e)=>{
                if(e.ColumnIndex!=result.Index || e.Button!=MouseButtons.Left) return;
                descending=!descending;
                Populate(true);
            };
            grid.Columns[0].HeaderCell.ToolTipText="全选或取消全部可更新项";
            grid.CellPainting+=PaintCheck;
            grid.Picked=Pick;
            grid.CellClick+=(s,e)=>{
                if(e.RowIndex<0 || e.ColumnIndex<=0 || !Ready()) return;
                var row=(AuditItem)grid.Rows[e.RowIndex].Tag;
                if(e.ColumnIndex==1 || e.ColumnIndex==5 && row.Repair!=null)
                {
                    if(!Locate(row)) return;
                    if(e.ColumnIndex==1) return;
                }
                if(e.ColumnIndex==5 && (row.Repair!=null || row.CanUpdate)) Start(new[]{row.Key},row.Repair!=null);
            };
            var top=new FlowLayoutPanel{Dock=DockStyle.Top,Height=29,WrapContents=false};
            top.Controls.Add(only);top.Controls.Add(summary);
            var footer=new TableLayoutPanel{Dock=DockStyle.Bottom,Height=33,ColumnCount=4,RowCount=1};
            var close=new Button{Text="关闭"};
            var reload=new Button{Text="重新检查"};
            foreach(var button in new[]{reload,all,update,close})
            {
                footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,25));
                button.Dock=DockStyle.Fill;
                footer.Controls.Add(button);
            }
            Controls.Add(grid);Controls.Add(status);Controls.Add(footer);Controls.Add(top);
            CancelButton=close;
            close.Click+=(s,e)=>Close();
            only.CheckedChanged+=(s,e)=>Populate();
            update.Click+=(s,e)=>UpdateLabels(false);
            all.Click+=(s,e)=>UpdateLabels(true);
            reload.Click+=(s,e)=>{if(Ready()) Reload();};
            timer.Tick+=(s,e)=>{
                if(CadApp.DocumentManager.MdiActiveDocument!=doc) return;
                try {markers.Refresh(doc.Editor);}
                catch(Autodesk.AutoCAD.Runtime.Exception){timer.Stop();}
            };
            CadApp.DocumentManager.DocumentActivated+=ActivatedDoc;
            CadApp.DocumentManager.DocumentToBeDestroyed+=ClosingDoc;
            Populate();
        }

        // Keep modified clicks out of CellClick so a range pick never queues a CAD command.
        private sealed class AuditGrid:DataGridView
        {
            internal Action<int,int,Keys> Picked;
            internal int AnchorRow=-1;
            internal bool PlainAnchor;
            private bool handled;

            internal void ResetSelection()
            {
                ClearSelection();
                AnchorRow=-1;
                PlainAnchor=false;
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                handled=false;
                var hit=HitTest(e.X,e.Y);
                if(e.Button==MouseButtons.Left && (hit.Type==DataGridViewHitTestType.Cell ||
                    hit.Type==DataGridViewHitTestType.ColumnHeader && hit.ColumnIndex==0))
                {
                    var modifiers=ModifierKeys & (Keys.Control|Keys.Shift);
                    if(hit.ColumnIndex==0 || modifiers!=Keys.None)
                    {
                        handled=true;
                        Focus();
                        Picked(hit.RowIndex,hit.ColumnIndex,modifiers);
                        return;
                    }
                    AnchorRow=hit.RowIndex;
                    PlainAnchor=true;
                }
                base.OnMouseDown(e);
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                if(handled){handled=false;return;}
                base.OnMouseUp(e);
            }

            protected override void OnKeyDown(KeyEventArgs e)
            {
                if(e.KeyCode==Keys.Space && CurrentRow!=null)
                {
                    var row=SelectedRows.Cast<DataGridViewRow>().FirstOrDefault(r=>((AuditItem)r.Tag).CanUpdate);
                    if(row!=null) Picked(row.Index,0,Keys.None);
                    e.SuppressKeyPress=true;
                    return;
                }
                base.OnKeyDown(e);
            }
        }

        private void PaintCheck(object sender,DataGridViewCellPaintingEventArgs e)
        {
            if(e.ColumnIndex!=0) return;
            if(e.RowIndex>=0 && grid.Rows[e.RowIndex].Tag is AuditItem row && row.CanUpdate) return;
            e.Paint(e.ClipBounds,e.PaintParts & ~DataGridViewPaintParts.ContentForeground);
            if(e.RowIndex==-1)
            {
                var state=eligible==0?CheckBoxState.UncheckedDisabled:checks.Count==0?CheckBoxState.UncheckedNormal:
                    checks.Count==eligible?CheckBoxState.CheckedNormal:CheckBoxState.MixedNormal;
                var size=CheckBoxRenderer.GetGlyphSize(e.Graphics,state);
                var rect=e.CellBounds;
                CheckBoxRenderer.DrawCheckBox(e.Graphics,new Point(rect.X+(rect.Width-size.Width)/2,
                    rect.Y+(rect.Height-size.Height)/2),state);
            }
            e.Handled=true;
        }

        private void SetCheck(DataGridViewRow view,bool value)
        {
            var row=(AuditItem)view.Tag;
            if(!row.CanUpdate) return;
            if(value) checks.Add(row.Key);
            else checks.Remove(row.Key);
            view.Cells[0].Value=value;
        }

        private void Pick(int index,int column,Keys modifiers)
        {
            if(index<0)
            {
                bool value=checks.Count<eligible;
                grid.ResetSelection();
                foreach(DataGridViewRow view in grid.Rows) SetCheck(view,value);
            }
            else
            {
                var currentRow=grid.Rows[index];
                bool shift=(modifiers & Keys.Shift)!=0;
                bool ctrl=(modifiers & Keys.Control)!=0;
                if(shift)
                {
                    if(grid.AnchorRow<0) grid.AnchorRow=index;
                    if(!ctrl) grid.ClearSelection();
                    for(int i=Math.Min(index,grid.AnchorRow);i<=Math.Max(index,grid.AnchorRow);i++)
                    {
                        grid.Rows[i].Selected=true;
                        SetCheck(grid.Rows[i],true);
                    }
                }
                else
                {
                    if(ctrl)
                    {
                        if(grid.AnchorRow<0) grid.ClearSelection();
                        bool include=!currentRow.Selected;
                        currentRow.Selected=include;
                        SetCheck(currentRow,include);
                        // Include the first row if the user started with an ordinary click.
                        if(grid.PlainAnchor && grid.AnchorRow>=0 && grid.Rows[grid.AnchorRow].Selected)
                            SetCheck(grid.Rows[grid.AnchorRow],true);
                    }
                    else if(column==0)
                    {
                        if(!((AuditItem)currentRow.Tag).CanUpdate) return;
                        if(!currentRow.Selected)
                        {
                            grid.ClearSelection();
                            currentRow.Selected=true;
                        }
                        bool value=!Equals(currentRow.Cells[0].Value,true);
                        foreach(DataGridViewRow view in grid.SelectedRows) SetCheck(view,value);
                    }
                    grid.AnchorRow=index;
                }
                grid.PlainAnchor=false;
            }
            SyncChecks();
        }

        private void SyncChecks()
        {
            summary.Text="检查 "+rows.Length+" 项    问题 "+rows.Count(r=>r.Issue!=null)+" 项    已勾选 "+checks.Count+" 项";
            update.Enabled=checks.Count>0;
            all.Enabled=eligible>0;
            grid.InvalidateCell(0,-1);
        }

        private void UpdateLabels(bool includeAll)
        {
            if(!Ready()) return;
            var ids=rows.Where(r=>r.CanUpdate && (includeAll || checks.Contains(r.Key))).Select(r=>r.Key).ToArray();
            if(ids.Length>0) Start(ids);
        }

        private bool Ready()
        {
            if(doc!=CadApp.DocumentManager.MdiActiveDocument || Requested!=null ||
                !string.IsNullOrEmpty(doc.CommandInProgress) || !doc.Database.TileMode)
            {status.Text="请结束当前命令并切回模型空间。";return false;}
            return true;
        }

        private static int ResultPriority(string issue)
        {
            if(issue==null) return 4;
            if(issue=="未标注" || issue=="关联失效") return 0;
            if(issue.Contains("数量") || issue=="待更新") return 1;
            if(issue.Contains("名称")) return 2;
            return 3;
        }

        private void Populate(bool sorting=false)
        {
            // A header click reorders the same objects. Keep the range anchor on its plant.
            var selected=sorting?new HashSet<AuditItem>(grid.SelectedRows.Cast<DataGridViewRow>()
                .Select(r=>(AuditItem)r.Tag)):null;
            var anchor=sorting && grid.AnchorRow>=0?(AuditItem)grid.Rows[grid.AnchorRow].Tag:null;
            bool plain=grid.PlainAnchor;
            if(!sorting){timer.Stop();markers.Clear();}
            grid.Columns["Status"].HeaderCell.SortGlyphDirection=descending?SortOrder.Descending:SortOrder.Ascending;
            var errors=rows.Count(r=>r.Issue!=null);
            eligible=rows.Count(r=>r.CanUpdate);
            status.Text=SlopeAction!=null
                ?(rows.Length==0?"模型空间中未找到关联坡度标注":"点击坡度标注定位，悬停查看详情，Ctrl 或 Shift 多选")
                :errors==0?"未发现问题":"点击名称定位，Ctrl 或 Shift 多选并勾选可更新项";
            grid.SuspendLayout();
            grid.Rows.Clear();
            // AuditPoints already gives a stable name/handle order within each result.
            var groups=rows.Where(r=>!only.Checked || r.Issue!=null).GroupBy(r=>r.Issue)
                .OrderBy(g=>ResultPriority(g.Key)).ThenBy(g=>g.Key,StringComparer.CurrentCulture);
            foreach(var row in (descending?groups.Reverse():groups).SelectMany(g=>g))
            {
                int index=grid.Rows.Add(checks.Contains(row.Key),row.Name,row.Actual,row.Marked,row.Issue??"正常","");
                var view=grid.Rows[index];view.Tag=row;
                var tint=row.Repair!=null || row.Issue=="关联失效"?Color.FromArgb(255,229,229):
                    row.Issue==null?Color.FromArgb(228,246,232):
                    row.Issue.Contains("数量") || row.Issue=="待更新"?Color.FromArgb(223,239,255):Color.FromArgb(255,244,213);
                view.DefaultCellStyle.BackColor=tint;
                view.DefaultCellStyle.SelectionBackColor=Color.FromArgb(tint.R-18,tint.G-24,tint.B-24);
                if(row.Repair!=null || row.CanUpdate)
                {
                    view.Cells[5]=new DataGridViewButtonCell{FlatStyle=FlatStyle.Standard};
                    view.Cells[5].Value=row.Repair??"更新";
                }
                foreach(DataGridViewCell cell in view.Cells)
                    cell.ToolTipText=(row.Detail??row.Name)+"  ·  "+(row.Issue??"正常")+"  #"+row.Key.Handle;
            }
            grid.ResetSelection();
            if(sorting)
            {
                foreach(DataGridViewRow view in grid.Rows)
                {
                    var row=(AuditItem)view.Tag;
                    if(selected.Contains(row)) view.Selected=true;
                    if(row==anchor){grid.AnchorRow=view.Index;grid.PlainAnchor=plain;}
                }
            }
            SyncChecks();
            grid.ResumeLayout();
        }

        private bool Locate(AuditItem row)
        {
            try
            {
                using(doc.LockDocument())
                using(var tx=doc.Database.TransactionManager.StartOpenCloseTransaction())
                {
                    var ids=row.Targets;
                    var boxes=ids.Where(id=>id.IsValid && !id.IsErased).Select(id=>(Entity)tx.GetObject(id,OpenMode.ForRead))
                        .Where(e=>{var l=(LayerTableRecord)tx.GetObject(e.LayerId,OpenMode.ForRead);return e.Visible && !l.IsOff && !l.IsFrozen;})
                        .Select(e=>e.Bounds).Where(b=>b.HasValue).Select(b=>b.Value).ToArray();
                    if(boxes.Length==0){status.Text="对象不可见或已删除，请重新检查。";return false;}
                    markers.Locate(doc.Editor,boxes);
                    if(markers.Visible) timer.Start();
                    status.Text=row.Name+"  ·  "+(row.Detail??"未标注");
                    return true;
                }
            }
            catch(Exception ex){status.Text=ex.Message;return false;}
        }

        private void Start(ObjectId[] ids,bool repair=false)
        {
            Rebind=SlopeAction!=null && repair;
            Requested=ids;
            try
            {
                doc.Window.Focus();
                doc.SendStringToExecute("LANDCAD_AUDITACTION\n",true,false,false);
            }
            catch(Exception ex){Requested=null;status.Text=ex.Message;}
        }

        internal void Completed()
        {
            Requested=null;
            if(!IsDisposed && IsHandleCreated) BeginInvoke(new Action(()=>{if(!IsDisposed && CadApp.DocumentManager.MdiActiveDocument==doc) Reload();}));
        }

        private void Reload()
        {
            try
            {
                var scroll=grid.FirstDisplayedScrollingRowIndex;
                using(doc.LockDocument())
                using(var tx=doc.Database.TransactionManager.StartTransaction())
                    rows=read(tx);
                checks.IntersectWith(rows.Where(r=>r.CanUpdate).Select(r=>r.Key));
                Populate();
                if(grid.RowCount>0 && scroll>=0) grid.FirstDisplayedScrollingRowIndex=Math.Min(scroll,grid.RowCount-1);
            }
            catch(Exception ex){status.Text=ex.Message;}
        }
        private void ActivatedDoc(object sender,DocEvent e){if(e.Document!=doc) Close();}
        private void ClosingDoc(object sender,DocEvent e){if(e.Document==doc) Close();}
        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            timer.Dispose();markers.Dispose();
            CadApp.DocumentManager.DocumentActivated-=ActivatedDoc;
            CadApp.DocumentManager.DocumentToBeDestroyed-=ClosingDoc;
            if(current==this) current=null;
            base.OnFormClosed(e);
        }
    }
}
