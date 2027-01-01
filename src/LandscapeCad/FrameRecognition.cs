using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace CadPlugins.LandscapeCad
{
    public sealed class FrameFormat
    {
        public string Name;
        public double Long,Short;
        public bool Enabled=true,Extended=true;
    }

    public sealed class FrameRecognition
    {
        public string Keywords="";
        public bool Other=true;
        public FrameFormat[] Formats=Defaults();
        static FrameFormat[] Defaults()
        {
            int[] edges={1189,841,594,420,297,210};
            return Enumerable.Range(0,5).Select(i=>new FrameFormat{Name="A"+i,Long=edges[i],Short=edges[i+1]}).ToArray();
        }
        internal static readonly FrameRecognition Standard=new FrameRecognition();
        static string SettingsFile=>Path.Combine(Path.GetDirectoryName(SheetLibrary.Home),"FrameRecognition.json");
        static FrameRecognition current;
        internal static FrameRecognition Current=>current??(current=Load(SettingsFile));
        internal static FrameRecognition Load(string path)
        {
            try{
                if(File.Exists(path)){
                    var saved=new ProjectJson().Deserialize<FrameRecognition>(File.ReadAllText(path));
                    saved.Validate();
                    return saved;
                }
            }catch(Exception ex){System.Diagnostics.Trace.WriteLine(ex.Message);}
            return new FrameRecognition();
        }
        internal void Apply(string path=null)
        {
            Validate();
            path=path??SettingsFile;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp=path+"."+Guid.NewGuid().ToString("N");
            File.WriteAllText(temp,new ProjectJson().Serialize(this));
            if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
            current=this;
        }
        // A complete scan can serve a narrower size selection without reopening any DWG.
        internal bool Covers(FrameRecognition next)
        {
            if(this==next)return true;
            if(Keywords!=next.Keywords||(!Other&&next.Other)||Formats.Length!=next.Formats.Length)return false;
            for(int i=0;i<Formats.Length;i++){
                var a=Formats[i];var b=next.Formats[i];
                if(a.Name!=b.Name||a.Short!=b.Short||a.Long!=b.Long||
                    (b.Enabled&&(!a.Enabled||b.Extended&&!a.Extended)))return false;
            }
            return true;
        }
        internal void Validate()
        {
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var f in Formats){
                if(string.IsNullOrWhiteSpace(f.Name)||!names.Add(f.Name)||f.Name.Contains("+"))
                    throw new ArgumentException("请填写不重复的图幅名称，名称中请勿使用加号。");
                if(!(f.Short>=140&&f.Long>=f.Short&&f.Long<=100000))
                    throw new ArgumentException(f.Name+" 的短边至少为 140 mm，长边应不小于短边且不超过 100000 mm。");
                if(Formats.Any(t=>t!=f&&Near(t.Short,f.Short)&&Near(t.Long,f.Long)))
                    throw new ArgumentException(f.Name+" 的尺寸与另一图幅重复。");
            }
            if(!Other&&!Formats.Any(f=>f.Enabled))throw new ArgumentException("请至少启用一种图幅。");
            words=(Keywords??"").Split(new[]{',','，',';','；','、','\n'},StringSplitOptions.RemoveEmptyEntries)
                .Select(s=>s.Trim()).Where(s=>s.Length>0).ToArray();
        }
        string[] words=Array.Empty<string>();
        internal bool Restricted=>words.Length!=0;
        internal bool Matches(string name){
            foreach(var word in words)if(name.IndexOf(word,StringComparison.OrdinalIgnoreCase)>=0)return true;
            return false;
        }
        static bool Near(double a,double b)=>Math.Abs(a-b)<=Math.Max(1,a*.002);
        // Identify the physical family before testing its switches. Otherwise a disabled
        // A2 could be reinterpreted as A4 at twice the scale, or as a custom size.
        internal string Label(double w,double h)=>Classify(w,h,out _);
        internal bool Accept(double w,double h){Classify(w,h,out bool ok);return ok;}
        string Classify(double w,double h,out bool ok)
        {
            double a=Math.Max(w,h),b=Math.Min(w,h);
            ok=Other;
            FrameFormat longer=null;
            foreach(var f in Formats){
                if(!Near(b,f.Short))continue;
                if(Near(a,f.Long)){ok=f.Enabled;return f.Name;}
                if(a>f.Long&&(longer==null||f.Long>longer.Long))longer=f;
            }
            if(longer==null)return "";
            ok=longer.Enabled&&longer.Extended;
            double steps=(a/longer.Long-1)*8;
            if(steps<.5||steps>16.5||!Near(a,longer.Long*(1+Math.Round(steps)/8))){
                ok&=Other;
                return "";
            }
            int k=(int)Math.Round(steps);
            return longer.Name+"+"+(k%2==1?k+"/8":k%4==2?k/2+"/4":k%8==4?k/4+"/2":(k/8).ToString());
        }
    }

    internal sealed class FrameRecognitionForm:Form
    {
        readonly TextBox keywords=new TextBox();
        readonly CheckBox other=new CheckBox{Text="识别其他非标准尺寸",AutoSize=true};
        readonly DataGridView grid=new DataGridView{
            RowHeadersVisible=false,AllowUserToAddRows=false,AllowUserToDeleteRows=false,
            AllowUserToResizeRows=false,MultiSelect=false,BackgroundColor=Color.White,
            BorderStyle=BorderStyle.FixedSingle,GridColor=Color.FromArgb(218,224,228),
            EditMode=DataGridViewEditMode.EditOnEnter,ColumnHeadersHeight=28,
            AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill};
        internal FrameRecognitionForm()
        {
            SheetUi.Init(this,"图框识别设置",490,436);
            AutoScaleMode=AutoScaleMode.Dpi;MinimumSize=Size.Empty;FormBorderStyle=FormBorderStyle.FixedDialog;
            MinimizeBox=MaximizeBox=false;BackColor=SystemColors.Control;
            void Put(Control c,int x,int y,int w,int h=26){c.SetBounds(x,y,w,h);Controls.Add(c);}
            void LabelAt(string s,int x,int y,int w,bool hint=false)=>Put(new Label{
                Text=s,TextAlign=ContentAlignment.MiddleLeft,ForeColor=hint?SystemColors.GrayText:SystemColors.ControlText},x,y,w,22);
            Button ButtonAt(string s,int x,int y,int w,Action run){
                var button=new Button{Text=s,UseVisualStyleBackColor=true};
                button.Click+=(a,b)=>run();Put(button,x,y,w,28);return button;
            }
            LabelAt("名称关键词",14,14,84);Put(keywords,100,14,376);
            LabelAt("匹配图块名、参照名或图层名。多个词用逗号分隔，留空自动识别。",14,42,465,true);
            LabelAt("识别图幅（mm）",14,78,152);
            ButtonAt("全部启用",235,74,79,()=>{grid.EndEdit();foreach(DataGridViewRow row in grid.Rows)row.Cells[0].Value=true;});
            ButtonAt("新增",320,74,74,()=>{
                int i=grid.Rows.Add(true,"","","",false);grid.CurrentCell=grid[1,i];grid.BeginEdit(true);
            });
            ButtonAt("删除",400,74,76,()=>{if(grid.CurrentRow!=null)grid.Rows.RemoveAt(grid.CurrentRow.Index);});
            grid.RowTemplate.Height=27;
            grid.AlternatingRowsDefaultCellStyle.BackColor=Color.FromArgb(244,248,249);
            grid.DefaultCellStyle.Alignment=grid.ColumnHeadersDefaultCellStyle.Alignment=DataGridViewContentAlignment.MiddleCenter;
            grid.DefaultCellStyle.SelectionBackColor=Color.FromArgb(214,233,244);
            grid.DefaultCellStyle.SelectionForeColor=Color.Black;
            foreach(string s in new[]{"启用","图幅","长边","短边","识别加长"}){
                DataGridViewColumn col=s=="启用"||s=="识别加长"?(DataGridViewColumn)new DataGridViewCheckBoxColumn():new DataGridViewTextBoxColumn();
                col.HeaderText=s;col.FillWeight=s=="启用"?58:100;col.SortMode=DataGridViewColumnSortMode.NotSortable;
                grid.Columns.Add(col);
            }
            Put(grid,14,110,462,194);
            Put(other,14,315,244);
            LabelAt("横竖图框自动匹配。取消启用时，同时排除该图幅的加长版。",14,343,462,true);
            Put(new Label{BorderStyle=BorderStyle.Fixed3D},14,378,462,2);
            ButtonAt("恢复默认",14,393,92,()=>Fill(new FrameRecognition()));
            AcceptButton=ButtonAt("确定",302,393,84,()=>{
                try{
                    var value=Read();
                    var json=new ProjectJson();
                    if(json.Serialize(value)!=json.Serialize(FrameRecognition.Current)){
                        value.Apply();DialogResult=DialogResult.OK;
                    }else DialogResult=DialogResult.Cancel;
                }catch(Exception ex){MessageBox.Show(this,ex.Message,Text,MessageBoxButtons.OK,MessageBoxIcon.Warning);}
            });
            CancelButton=ButtonAt("取消",392,393,84,()=>DialogResult=DialogResult.Cancel);
            Fill(FrameRecognition.Current);
        }
        void Fill(FrameRecognition value){
            keywords.Text=value.Keywords;other.Checked=value.Other;grid.Rows.Clear();
            foreach(var f in value.Formats)grid.Rows.Add(f.Enabled,f.Name,f.Long.ToString(),f.Short.ToString(),f.Extended);
        }
        internal FrameRecognition Read(){
            grid.EndEdit();
            var list=new List<FrameFormat>();
            foreach(DataGridViewRow row in grid.Rows){
                var c=row.Cells;
                if(!double.TryParse(Convert.ToString(c[2].Value),out double a)||!double.TryParse(Convert.ToString(c[3].Value),out double b))
                    throw new ArgumentException("请填写第 "+(row.Index+1)+" 行的长边和短边尺寸。");
                list.Add(new FrameFormat{Enabled=Equals(c[0].Value,true),Name=Convert.ToString(c[1].Value).Trim(),
                    Long=a,Short=b,Extended=Equals(c[4].Value,true)});
            }
            var rules=new FrameRecognition{Keywords=keywords.Text.Trim(),Other=other.Checked,Formats=list.ToArray()};
            rules.Validate();return rules;
        }
    }
}
