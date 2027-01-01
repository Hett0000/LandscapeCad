using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

// Metadata only. Does not load Autodesk assemblies or invoke native CAD code.
class ApiContractTests
{
    static readonly Dictionary<string,HashSet<string>> events=new Dictionary<string,HashSet<string>>();
    static int Main(string[] args)
    {
        try {
            foreach(string path in args) using(var stream=File.OpenRead(path)) using(var pe=new PEReader(stream)) {
                var md=pe.GetMetadataReader();
                foreach(var handle in md.TypeDefinitions) {
                    var type=md.GetTypeDefinition(handle);
                    string name=md.GetString(type.Namespace)+"."+md.GetString(type.Name);
                    var members=new HashSet<string>();
                    foreach(var ev in type.GetEvents()) members.Add(md.GetString(md.GetEventDefinition(ev).Name));
                    events[name]=members;
                }
            }
            int count=0;
            foreach(string name in new[]{"Idle","SystemVariableChanged","PreTranslateMessage","EnterModal","LeaveModal"}) Require("Autodesk.AutoCAD.ApplicationServices.Core.Application",name,ref count);
            foreach(string name in new[]{"DocumentActivated","DocumentToBeDestroyed"}) Require("Autodesk.AutoCAD.ApplicationServices.DocumentCollection",name,ref count);
            foreach(string name in new[]{"CommandWillStart","CommandEnded","CommandCancelled","CommandFailed"}) Require("Autodesk.AutoCAD.ApplicationServices.Document",name,ref count);
            foreach(string suffix in new[]{"String","Point","Corner","Distance","Angle","Double","Integer","Keyword","Entity","NestedEntity","Selection"}) {
                Require("Autodesk.AutoCAD.EditorInput.Editor","PromptingFor"+suffix,ref count);
                Require("Autodesk.AutoCAD.EditorInput.Editor","PromptedFor"+suffix,ref count);
            }
            Console.WriteLine("TOTAL "+count+" PASS SDK event contracts");return 0;
        } catch(Exception ex) {Console.Error.WriteLine(ex.Message);return 1;}
    }
    static void Require(string type,string name,ref int count)
    {
        HashSet<string> members;
        if(!events.TryGetValue(type,out members) || !members.Contains(name)) throw new Exception("Missing SDK event: "+type+"."+name);
        count++;
    }
}
