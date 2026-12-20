using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using OptiRelay;

class Checks
{
    static string Call(string method,string body) => (string)typeof(Program).GetMethod(method,BindingFlags.NonPublic|BindingFlags.Static).Invoke(null,new object[]{body});
    static string B(string s)=>Convert.ToBase64String(Encoding.UTF8.GetBytes(s));
    static void Verify(bool condition,string test){if (!condition) throw new Exception(test);Console.WriteLine("PASS "+test);}
    static void Main(string[] args)
    {
        string path=args[0];
        Verify(Moderation.Check("abc")=="ERR UNAVAILABLE","missing dictionary");
        Moderation.Load(path);
        string bad=File.ReadLines(path).First(x=>x.Length==3 && x.All(c=>c>=0x4e00 && c<=0x9fff));
        Verify(Moderation.Check(bad)=="ERR SENSITIVE","blocked");
        Verify(Moderation.Check(bad.Insert(1,". "))=="ERR SENSITIVE","separator");
        Verify(Moderation.Check("欢乐城堡")=="OK","ordinary");
        Verify(Moderation.Check("1234567890123")=="ERR INVALID","length");
        Verify(Moderation.DecodeAndCheck("!!!",out _)=="ERR INVALID","base64");
        Verify(Moderation.DecodeAndCheck("/w==",out _)=="ERR INVALID","utf8");
        string file=Path.GetTempFileName();
        try{
            typeof(Program).GetField("_storePath",BindingFlags.NonPublic|BindingFlags.Static).SetValue(null,file);
            string ok=B("欢乐城堡");
            Verify(Call("Publish","12|"+ok)=="OK 1","publish");
            string old=File.ReadAllText(file);
            Verify(Call("Publish","12|"+B(bad))=="ERR SENSITIVE","reject overwrite");
            Verify(Call("Publish","12|\n13|"+B(bad))=="ERR SENSITIVE","batch");
            Verify(Call("Query","12").Contains(ok)&&File.ReadAllText(file)==old,"preserve memory and disk");
            Verify(Call("Publish","12|")=="OK 1"&&!Call("Query","12").Contains(ok),"clear");
        }finally{File.Delete(file);}
    }
}
