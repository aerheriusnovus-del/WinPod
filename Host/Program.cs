using WinPod.Core;

namespace WinPod
{
    internal static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            using var guard = new Mutex(true, @"Local\" + Wire.Name, out var first);
            if (!first)
            {
                if (!args.Contains("--tray"))
                {
                    try
                    {
                        Wire.Send(new(args.Contains("--exit") ? "exit" : "open")).GetAwaiter().GetResult();
                    }
                    catch (Exception e)
                    {
                        MessageBox.Show(e.Message, "WinPod");
                    }
                }
                return;
            }
            if (args.Contains("--exit"))
            {
                return;
            }

            ApplicationConfiguration.Initialize();
            L.Initialize(["zh"]);
            try
            {
                using var host = new TrayHost(args.Contains("--tray"));
                Application.Run(host);
            }
            catch (Exception e)
            {
                MessageBox.Show(e.Message, "WinPod");
            }
        }
    }
}

namespace WinPod.Services
{
    internal static class AppPaths
    {
        public static string DataDirectory => WinPod.Wire.Profile;
        public static Action<string>? Diagnostic;
        public static void Log(string message) => Diagnostic?.Invoke(message);
    }
}
