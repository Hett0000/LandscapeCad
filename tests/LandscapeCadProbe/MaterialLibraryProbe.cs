using System;
using System.Linq;
using System.Xml.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Geometry;
using CadPlugins.LandscapeCad;
using Forms=System.Windows.Forms;

internal static class MaterialLibraryProbe
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr window,int message,IntPtr param,IntPtr location);

    static void Swatch(Forms.DataGridView grid,int row,int releaseRow)
    {
        IntPtr At(int i){
            var r=grid.GetCellDisplayRectangle(grid.Columns["Color"].Index,i,false);
            return new IntPtr(((r.Top+r.Height/2)<<16)|(r.Left+11));
        }
        SendMessage(grid.Handle,0x201,new IntPtr(1),At(row));
        SendMessage(grid.Handle,0x200,new IntPtr(1),At(releaseRow));
        SendMessage(grid.Handle,0x202,IntPtr.Zero,At(releaseRow));
        Forms.Application.DoEvents();
    }

    static void Verify(bool value,string name)
    {
        if(!value)throw new InvalidOperationException("Material library: "+name);
    }
    static void Capture(Forms.Control c,string name)
    {
        using(var image=new System.Drawing.Bitmap(c.Width,c.Height)){
            c.DrawToBitmap(image,new System.Drawing.Rectangle(0,0,c.Width,c.Height));
            image.Save(name+".png",System.Drawing.Imaging.ImageFormat.Png);
        }
    }
    internal static void Check(Document doc)
    {
        var m=new MaterialVariant{Name="花岗岩",Color="芝麻黑",Spec="600x300x50厚",MethodHint=" 台阶 "};
        Verify(m.Lines(0).Single()=="600x300x50厚 芝麻黑花岗岩 台阶" &&
            m.Lines(1).SequenceEqual(new[]{"600x300x50厚","芝麻黑花岗岩 台阶"}) &&
            m.Lines(2).SequenceEqual(new[]{"芝麻黑花岗岩","600x300x50厚 台阶"}),"line layout");
        var plain=m.Copy();plain.MethodHint="";
        Verify(plain.Key!=m.Key&&plain.SpecKey==m.SpecKey&&plain.Lines(0).Single()=="600x300x50厚 芝麻黑花岗岩","identity");
        var b=MaterialBook.Examples();
        b.Rows[0].MethodHint="园路";
        b.Rows[3].ColorIndex=b.Rows[4].ColorIndex=250;
        b.Rows[5].ColorIndex=51;
        b.Rows[6].ColorIndex=b.Rows[7].ColorIndex=32;
        b.LastId=b.Rows[1].Id;
        Verify(MaterialInk.Foreground(System.Drawing.Color.Blue)==System.Drawing.Color.White &&
            MaterialInk.Foreground(System.Drawing.Color.Yellow)==System.Drawing.Color.Black &&
            MaterialInk.Foreground(System.Drawing.Color.Empty)==System.Drawing.Color.Black,"contrast");
        int picks=0;
        short? Pick(short current){
            picks++;
            return current==0?(short?)9:null;
        }
        using(var f=new MaterialManager(b.Rows,b.LastId,()=>Array.Empty<MaterialVariant>(),Pick){Opacity=0}){
            f.Show(); f.PerformLayout();
            var g=(Forms.DataGridView)f.Controls.Find("Materials",true).Single();
            Verify(g.Columns["Spec"].DisplayIndex+1==g.Columns["MethodHint"].DisplayIndex &&
                g.Columns["MethodHint"].DisplayIndex+1==g.Columns["Unit"].DisplayIndex,"column order");
            g.Rows[4].Selected=true;
            g.Rows[5].Selected=true;
            Verify(g.SelectedRows.Count>1,"multi selection setup");
            Swatch(g,1,1);
            Verify(picks==1&&g.SelectedRows.Count==1&&g.SelectedRows[0].Index==1&&
                ((MaterialVariant)g.Rows[0].Tag).ColorIndex==9,"swatch click from multiple selected rows "+picks);
            Swatch(g,3,5);
            Verify(picks==1&&g.SelectedRows.Count==1,"swatch drag cancelled");
            Swatch(g,3,3);
            Verify(picks==2&&((MaterialVariant)g.Rows[3].Tag).ColorIndex==250,"cancel color dialog");
            ((Forms.Button)f.Controls.Find("Undo",true).Single()).PerformClick();
            Verify(((MaterialVariant)g.Rows[0].Tag).ColorIndex==0,"undo");
            Swatch(g,1,1);
            g.CurrentCell=g.Rows[1].Cells["MethodHint"];
            g.BeginEdit(true);
            g.EditingControl.Text="台阶";
            g.EndEdit();
            Capture(f,"materials");
            f.AcceptButton.PerformClick();
            b.Rows=f.Result;
        }
        Verify(b.Rows.Take(3).All(x=>x.ColorIndex==9)&&b.Rows[3].ColorIndex==250 &&
            b.Families("","台阶").Single().Single().Id==b.LastId,"family and search");
        using(var p=new MaterialPicker(doc){Opacity=0}){
            p.Reload(b); p.Show(); p.PerformLayout();
            Verify(!p.Controls.Find("Start",true).Any()&&!p.Controls.Find("Preview",true).Any() &&
                p.Controls.Find("Diagonal",true).Single().Visible,"compact material picker");
            var menu=p.PrepareVariants(0);
            Verify(menu.Items[1].Text=="600×300×50 台阶"&&menu.Items[2].Text=="300×300×30","popup");
            Capture(p,"picker");
        }
        MaterialExcel.Write("materials.xlsx",b.Rows);
        var read=MaterialExcel.Read("materials.xlsx");
        Verify(read[1].ColorIndex==9&&read[1].MethodHint=="台阶"&&read[1].Notes=="园路铺面","xlsx");
        XNamespace ns="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var old=new[]{"类型 名称 颜色 饰面 规格 单位 备注","石材 花岗岩 黑色 光面 600 m² 场地"};
        PointScheduleExcel.WriteWorkbook("legacy.xlsx","物料",new XElement(ns+"worksheet",new XElement(ns+"sheetData",
            old.Select((line,i)=>new XElement(ns+"row",new XAttribute("r",i+1),
                line.Split(' ').Select((v,c)=>PointScheduleExcel.Cell(v,c,i+1,0,false)))))));
        var legacy=MaterialExcel.Read("legacy.xlsx").Single();
        Verify(legacy.ColorIndex==0&&legacy.MethodHint==""&&legacy.Notes=="场地","legacy xlsx");
        var db=doc.Database;
        using(var tx=db.TransactionManager.StartTransaction()){
            b.Save(db,tx);
            var saved=MaterialBook.Read(db,tx).Rows[1];
            Verify(saved.ColorIndex==9&&saved.MethodHint=="台阶","drawing");
            var settings=Commands.MaterialSettings(db,tx);
            var label=new DrawingItem{Role=Drawing.Label,LabelPlacement=LabelPlacement.ViewAligned,
                Material=m,MaterialLayout=0,Sources=Array.Empty<string>()};
            var leader=Commands.CreateViewLabel(db,tx,Drawing.Model(db,tx),settings,label,new DrawingItem{Role=Drawing.PavingArea},
                Point3d.Origin,new Point3d(4,4,0),new Point3d(20,4,0),Vector3d.XAxis,Commands.MaterialContents(m,0));
            using(var text=leader.MText)Verify(text.Text.EndsWith("花岗岩 台阶"),"leader");
            Commands.ReplaceMaterial(leader,tx,settings,b.Rows[0]);
            using(var text=leader.MText)Verify(text.Text.EndsWith("花岗岩 园路"),"replace");
        }
    }
}
