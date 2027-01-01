using System;
using System.Runtime.InteropServices;
using CadAutoIME;

class PolicyTests
{
    static int passed;
    static void Check(bool ok,string name) { if(!ok) throw new Exception("FAIL " + name); passed++; Console.WriteLine("PASS " + name); }
    static void Mode(InputMode expected,InputContext c,string name) { Check(InputPolicy.Classify(c)==expected,name); }
    static int Main()
    {
        try {
            Mode(InputMode.English,new InputContext{Command="MTEXT",DrawingFocus=true,Prompt=PromptKind.Point},"MTEXT placement stays English");
            Mode(InputMode.Chinese,new InputContext{Command="MTEXT",DrawingFocus=true,InPlaceEditor=true},"MTEXT actual editor is Chinese");
            Mode(InputMode.English,new InputContext{Command="MTEXT",InPlaceEditor=true,Editable=true,Numeric=true},"ribbon text height stays English while editor is open");
            Mode(InputMode.English,new InputContext{InPlaceEditor=true,CommandFocus=true},"command focus does not inherit text editor mode");
            Mode(InputMode.Chinese,new InputContext{Prompt=PromptKind.String,ChineseStringPrompt=true,CommandFocus=true},"recognized text content prompt");
            Mode(InputMode.English,new InputContext{Prompt=PromptKind.String,CommandFocus=true},"unknown string prompt is English");
            Mode(InputMode.English,new InputContext{Prompt=PromptKind.String,ChineseStringPrompt=true,Editable=true},"unrelated dialog does not inherit command prompt");
            foreach(string container in new[]{"layer","block","rename"}) {
                Mode(InputMode.Chinese,new InputContext{Editable=true,Container=container,Field="name"},container + " naming");
                Mode(InputMode.English,new InputContext{Editable=true,Container=container},container + " unknown field");
                Mode(InputMode.English,new InputContext{Container=container,Field="name"},container + " non-editable label");
            }
            Mode(InputMode.Chinese,new InputContext{Editable=true,Container="attribute",Field="value"},"attribute value");
            Mode(InputMode.English,new InputContext{Editable=true,Container="attribute",Field="name"},"attribute tag is not value");
            Mode(InputMode.Chinese,new InputContext{Editable=true,Container="properties",Field="content"},"text contents property");
            Mode(InputMode.English,new InputContext{Editable=true,Container="properties",Numeric=true},"properties numeric value");
            foreach(string label in new[]{"文件名", "Search", "路径", "Font name", "Style name"}) Check(InputPolicy.FieldFromLabel(label)=="","exclude " + label);
            foreach(string label in new[]{"名称(N):","Name:","新名称","Block name"}) Check(InputPolicy.FieldFromLabel(label)=="name","name label " + label);
            foreach(string label in new[]{"高度", "Width", "Angle", "Scale"}) Check(InputPolicy.FieldFromLabel(label)=="numeric","numeric label " + label);
            Check(InputPolicy.IsChinesePrompt("_.TEXT","输入文字:"),"localized TEXT content");
            Check(!InputPolicy.IsChinesePrompt("TEXT","输入文字样式名:"),"TEXT style prompt exclusion");
            Check(!InputPolicy.IsChinesePrompt("OPEN","Enter file name:"),"OPEN path");
            Check(InputPolicy.IsChinesePrompt("DIMLINEAR","Enter dimension text <10>:"),"dimension override");
            Check(InputPolicy.IsChinesePrompt("-LAYER","输入新图层名称:"),"layer create prompt");
            Check(!InputPolicy.IsChinesePrompt("-LAYER","输入选项:"),"layer options");
            Check(!InputPolicy.IsChinesePrompt("-WBLOCK","输入块文件名:"),"WBLOCK output filename");
            Check(!InputPolicy.IsChinesePrompt("CUSTOMPLUGIN","Enter text:"),"third party command not guessed");
            var s = new SwitchSession();
            Check(s.Enter("a",InputMode.Chinese,100),"new scene starts");
            Check(!s.Enter("a",InputMode.Chinese,110),"duplicate scene coalesced");
            s.Attempted(); s.Complete();
            Check(!s.Enter("a",InputMode.Chinese,120) && !s.Pending,"confirmed scene not reasserted");
            s.Override();
            Check(!s.Enter("a",InputMode.Chinese,130) && s.Manual,"manual mode survives duplicate focus");
            Check(s.Enter("b",InputMode.English,140) && !s.Manual,"new input restores policy");
            s.Attempted();s.Attempted();s.Attempted();
            Check(!s.CanAttempt(150),"maximum three attempts");
            s.Enter("c",InputMode.Chinese,200);
            Check(s.CanAttempt(350) && !s.CanAttempt(351),"150ms retry deadline");
            int old=s.Generation; s.Reset();
            Check(s.Generation!=old && !s.Pending,"disable/foreground loss invalidates queued work");
            s.Enter("c",InputMode.Chinese,500); s.Override();
            Check(!s.CanAttempt(501),"manual switch cancels pending retry");
            Check(s.Enter("c",InputMode.English,502),"semantic change on same control");
            Check(Marshal.SizeOf(typeof(TfProfile))==88,"x64 TSF profile ABI size");
            Check(Marshal.OffsetOf(typeof(TfProfile),"Hkl").ToInt32()==72,"x64 TSF HKL offset");
            Console.WriteLine("TOTAL " + passed + " PASS"); return 0;
        } catch(Exception ex) {Console.Error.WriteLine(ex.Message);return 1;}
    }
}
