using TapAsk.Core;

namespace TapAsk.Setup;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        try
        {
            var options = SetupOptions.Parse(args);
            var installer = new Installer();
            if (options.Help)
            {
                MessageBox.Show("双击安装程序可选择安装目录。\n\n--installto <目录>  指定安装位置\n--silent  静默安装，不启动 TapAsk", "TapAsk 安装程序");
                return 0;
            }
            if (options.Silent)
            {
                installer.InstallAsync(options.Directory ?? installer.DefaultDirectory, options).GetAwaiter().GetResult();
                return 0;
            }
            using var form = new InstallForm(installer.DefaultDirectory, installer.InstalledDirectory is not null,
                path => installer.InstallAsync(path, options));
            if (options.Directory is not null) form.DirectoryText = options.Directory;
            Application.Run(form);
            return form.Installed ? 0 : 1;
        }
        catch (Exception ex) when (Installer.IsExpectedFailure(ex))
        {
            if (!args.Contains("--silent") && !args.Contains("-s"))
                MessageBox.Show(ex.Message, "无法安装 TapAsk", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }
}

internal sealed record SetupOptions(bool Silent, bool Help, string? Directory, string? Log, bool Verbose, string[] AppArguments)
{
    public static SetupOptions Parse(string[] args)
    {
        bool silent = false, help = false, verbose = false;
        string? directory = null, log = null;
        string[] appArguments = [];
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--silent": case "-s": silent = true; break;
                case "--help": case "-h": help = true; break;
                case "--verbose": case "-v": verbose = true; break;
                case "--installto": case "-t": directory = Value(args, ref i); break;
                case "--log": case "-l": log = Value(args, ref i); break;
                case "--": appArguments = args[(i + 1)..]; i = args.Length; break;
                default: throw new ArgumentException("无法识别安装参数：" + args[i]);
            }
        }
        return new(silent, help, directory, log, verbose, appArguments);
    }

    private static string Value(string[] args, ref int index)
    {
        if (++index >= args.Length || string.IsNullOrWhiteSpace(args[index]))
            throw new ArgumentException("安装参数缺少路径。");
        return args[index];
    }
}
