namespace TapAsk.Setup;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
#if !NETFRAMEWORK
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
#endif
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

internal sealed class SetupOptions
{
    public bool Silent { get; private set; }
    public bool Help { get; private set; }
    public string? Directory { get; private set; }
    public string? Log { get; private set; }
    public bool Verbose { get; private set; }
    public string[] AppArguments { get; private set; } = [];

    public static SetupOptions Parse(string[] args)
    {
        var options = new SetupOptions();
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--silent": case "-s": options.Silent = true; break;
                case "--help": case "-h": options.Help = true; break;
                case "--verbose": case "-v": options.Verbose = true; break;
                case "--installto": case "-t": options.Directory = Value(args, ref i); break;
                case "--log": case "-l": options.Log = Value(args, ref i); break;
                case "--": options.AppArguments = args.Skip(i + 1).ToArray(); return options;
                default: throw new ArgumentException("无法识别安装参数：" + args[i]);
            }
        }
        return options;
    }

    private static string Value(string[] args, ref int index)
    {
        if (++index >= args.Length || string.IsNullOrWhiteSpace(args[index]))
            throw new ArgumentException("安装参数缺少路径。");
        return args[index];
    }
}
