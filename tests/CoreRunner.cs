using System;
using System.IO;
using GuardStudy.Desktop;

internal static class CoreRunner
{
    private static int Main(string[] args)
    {
        string root = args.Length == 0 ? Directory.GetCurrentDirectory() : Path.GetFullPath(args[0]);
        string output = args.Length > 1 ? Path.GetFullPath(args[1]) : Path.Combine(root, ".local", "core-checks");
        try
        {
            int checks = 0;
            CoreChecks.Run(root, output, message => { checks++; Console.WriteLine("PASS " + message); });
            Console.WriteLine("PASS Core acceptance complete: " + checks + " groups");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }
}
