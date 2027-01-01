using System;
using CadAutoIME;

class TangentTests
{
    static int count;
    static void Check(bool ok,string label) {if(!ok)throw new Exception("FAIL "+label);count++;Console.WriteLine("PASS "+label);}
    static void Content(string title,int edit,int parent,string label)
    {
        string kind=TangentRules.DialogKind(title);
        string field=TangentRules.Field(kind,edit,parent);
        Check(InputPolicy.Classify(new InputContext {Editable=true,Container="tangent-annotation",Field=field})==InputMode.Chinese,label);
    }
    static int Main()
    {
        try {
            Content("引出标注",1001,1032,"leader upper nested combo");
            Content("引出标注",1001,1035,"leader lower nested combo");
            Content("编辑引出标注",1001,1032,"actual modify-dialog upper text");
            Content("编辑引出标注",1001,1035,"modify-dialog lower text");
            Content("箭头引注",1001,1048,"arrow upper nested combo");
            Content("箭头引注",1001,1103,"arrow lower nested combo");
            Content("做法标注",1023,0,"composing multiline edit");
            Content("图名标注",1001,1095,"drawing name nested combo");
            foreach(string title in new[]{"引出标注","编辑引出标注","箭头引注","做法标注","图名标注"}) {
                Check(TangentRules.Field(TangentRules.DialogKind(title),1001,1052)=="","height is not text: "+title);
                Check(TangentRules.Field(TangentRules.DialogKind(title),1001,9999)=="","unknown field stays English: "+title);
            }
            Check(TangentRules.DialogKind("编辑属性")=="","unrelated edit dialog excluded");
            Check(TangentRules.DialogKind("图名标注文件搜索")=="","dialog title match is exact");
            Check(TangentRules.Field("",1001,1032)=="","reused child IDs alone are insufficient");
            Check(InputPolicy.Classify(new InputContext {Command="TLEADER",DrawingFocus=true,Prompt=PromptKind.Point})==InputMode.English,"TLeader point phase English");
            Check(InputPolicy.Classify(new InputContext {Command="TOBJEDIT",DrawingFocus=true,Prompt=PromptKind.Selection})==InputMode.English,"TObjEdit selection English");
            Check(InputPolicy.Classify(new InputContext {Editable=true,Container="tangent-annotation",Field="numeric",Numeric=true})==InputMode.English,"numeric overrides annotation context");
            Check(InputPolicy.Classify(new InputContext {Container="tangent-annotation",Field="content"})==InputMode.English,"non-editable labels excluded");
            Check(InputPolicy.FieldFromLabel("上标注文字：")=="content","T20 static upper label");
            Check(InputPolicy.FieldFromLabel("下标文字：")=="content","T20 static lower label");
            Check(InputPolicy.FieldFromLabel("字高<")=="numeric","T20 text height label");
            Check(InputPolicy.FieldFromLabel("文字样式：")=="","T20 text style remains excluded");
            Check(TangentRules.IsInline("Edit",6000,0x50001084,"Afx:variable",59648,true),"actual T20 inline native signature");
            Check(!TangentRules.IsInline("Edit",6000,0x50001084,"Afx:variable",59648,false),"inline requires MDI ancestry");
            Check(!TangentRules.IsInline("Edit",6000,0x50001084,"ComboBox",59648,true),"inline requires canvas parent");
            Check(!TangentRules.IsInline("Edit",6000,0x50001084,"Afx:variable",0,true),"inline requires observed canvas ID");
            Check(!TangentRules.IsInline("Edit",6001,0x50001084,"Afx:variable",59648,true),"unrecognized inline ID excluded");
            Check(!TangentRules.IsInline("Edit",6000,0x50001080,"Afx:variable",59648,true),"single-line numeric style excluded");
            Check(!TangentRules.IsInline("Edit",6000,0x50003084,"Afx:variable",59648,true),"ES_NUMBER editor excluded");
            Check(!TangentRules.IsInline("Edit",6000,0x50001884,"Afx:variable",59648,true),"read-only editor excluded");
            var pane=new FocusInfo {Editable=false};
            pane.MergeNative(new FocusInfo {Editable=true,Container="tangent-inline",Field="content",NativeTextRule=true});
            Check(pane.Editable && pane.Container=="tangent-inline" && pane.Field=="content","UIA Pane cannot erase known native Edit");
            Check(InputPolicy.Classify(new InputContext {Editable=pane.Editable,Container=pane.Container,Field=pane.Field,InPlaceEditor=false})==InputMode.Chinese,"inline works while TEXTEDITOR is zero");
            var late=new FocusInfo {Editable=true,Container="properties",Field="numeric"};
            late.MergeNative(new FocusInfo {Editable=true,Container="tangent-annotation",Field="content",NativeTextRule=true});
            Check(late.Container=="tangent-annotation" && late.Field=="content","known native field outranks misleading accessibility label");
            Console.WriteLine("TOTAL "+count+" PASS");return 0;
        } catch(Exception ex) {Console.Error.WriteLine(ex);return 1;}
    }
}
