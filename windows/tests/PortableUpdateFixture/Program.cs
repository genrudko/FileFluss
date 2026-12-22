// Disposable installer fixture only. No shell integration or user data.
using System.Text.Json;

internal static class Program
{
    static int Main(string[] args)
    {
        if(args.Length==2&&args[0]=="--wait")
        {
            for(int i=0;i<600&&!File.Exists(args[1]);i++)Thread.Sleep(100);
            return File.Exists(args[1])?0:1;
        }
        if(args.Length==3&&args[0]=="--portable-update-start")
        {
            using var marker=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory,"FileFluss.portable.json")));
            string version=marker.RootElement.GetProperty("version").GetString()!;
            if(File.Exists(Path.Combine(AppContext.BaseDirectory,"fixture-start-failure.txt")))return 19;
            var temp=Path.Combine(args[1],"started.tmp");
            File.WriteAllBytes(temp,JsonSerializer.SerializeToUtf8Bytes(new{nonce=args[2],version,pid=Environment.ProcessId}));
            File.Move(temp,Path.Combine(args[1],"started.json"));
            return 0;
        }
        return 0;
    }
}
