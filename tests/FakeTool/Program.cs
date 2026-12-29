// 測試用的目標程式：第一個參數決定行為
using System.Diagnostics;
using System.Text;
using System.Text.Json;

static Process Child(params string[] args) => Process.Start(new ProcessStartInfo(Environment.ProcessPath!, args) { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory })!;
static void Print(string text)
{
    var bytes = Encoding.UTF8.GetBytes(text);
    using var o = Console.OpenStandardOutput();
    o.Write(bytes);
    o.Flush();
}

switch (args[0])
{
    case "args": Print(JsonSerializer.Serialize(args[1..])); return 0;
    case "env": Print(JsonSerializer.Serialize(args[1..].ToDictionary(n => n, Environment.GetEnvironmentVariable))); return 0;
    case "cwd": Print(Environment.CurrentDirectory); return 0;
    case "touch": File.WriteAllText(args[1], "x"); return 0;
    case "exit": return int.Parse(args[1]);
    case "stdin": Print(Console.In.ReadToEnd().Length.ToString()); return 0;
    case "secret":
        var secret = Environment.GetEnvironmentVariable("KW_PASSWORD")!;
        Print("a " + secret[..3]);
        Thread.Sleep(200);
        Print(secret[3..] + " b");
        Console.Error.Write("err " + secret);
        return 0;
    case "flood": Print(new string('x', int.Parse(args[1]))); return 0;
    case "leave-child": Child("sleep", "8"); Print("done"); return 0;
    case "tree":
        using (var child = Child("sleep", "60"))
        {
            File.WriteAllText(args[1], $"{Environment.ProcessId} {child.Id}");
            Thread.Sleep(60_000);
        }
        return 0;
    case "sleep": Thread.Sleep(int.Parse(args[1]) * 1000); return 0;
    default: return 99;
}
