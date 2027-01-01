using System;
using CadAutoIME;

class HostTests
{
    static int Main(string[] args)
    {
        if(args.Length != 1 || args[0] != HostCompatibility.Band) return 2;
        int count=0;
        for(int major=22;major<=27;major++) for(int minor=-1;minor<=5;minor++) {
            bool expected = args[0] == "2020" ? major==23 && minor==1 :
                args[0] == "2021-2024" ? major==24 && minor>=0 && minor<=3 :
                args[0] == "2025-2026" ? major==25 && minor>=0 && minor<=1 : major==26 && minor==0;
            if(HostCompatibility.Supports(major,minor) != expected) {
                Console.Error.WriteLine("FAIL host gate "+major+"."+minor);return 1;
            }
            count++;
        }
        Console.WriteLine("Band="+HostCompatibility.Band+" Framework="+HostCompatibility.Framework);
        Console.WriteLine("TOTAL "+count+" PASS host versions (including past/future exclusions)");return 0;
    }
}
