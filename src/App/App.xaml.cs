using System.Windows;

namespace DragonbornsLedger.App;

public partial class App : Application
{
    private void OnStartup(object sender, StartupEventArgs e)
    {
        string? smokeTestOutDir = null;
        string? initialSourceId = null;
        string? mode = null;
        var extraArgs = new List<string>();

        for (var i = 0; i < e.Args.Length; i++)
        {
            if (e.Args[i].Equals("--smoke-test", StringComparison.OrdinalIgnoreCase) && i + 1 < e.Args.Length)
            {
                mode = "smoke";
                smokeTestOutDir = e.Args[++i];
            }
            else if (e.Args[i].Equals("--smoke-part-c", StringComparison.OrdinalIgnoreCase) && i + 1 < e.Args.Length)
            {
                mode = "smokepartc";
                smokeTestOutDir = e.Args[++i];
            }
            else if (e.Args[i].Equals("--smoke-release", StringComparison.OrdinalIgnoreCase) && i + 1 < e.Args.Length)
            {
                mode = "smokerelease";
                smokeTestOutDir = e.Args[++i];
            }
            else if (e.Args[i].Equals("--test-weapons-step3", StringComparison.OrdinalIgnoreCase) && i + 1 < e.Args.Length)
            {
                mode = "weaponsstep3";
                smokeTestOutDir = e.Args[++i];
            }
            else if (e.Args[i].Equals("--smoke-launch", StringComparison.OrdinalIgnoreCase) && i + 1 < e.Args.Length)
            {
                mode = "smokelaunch";
                smokeTestOutDir = e.Args[++i];
            }
            else if (e.Args[i].Equals("--test-ondemand", StringComparison.OrdinalIgnoreCase) && i + 1 < e.Args.Length)
            {
                mode = "ondemand";
                smokeTestOutDir = e.Args[++i];
            }
            else if (e.Args[i].Equals("--test-kill-seed", StringComparison.OrdinalIgnoreCase) && i + 1 < e.Args.Length)
            {
                mode = "killseed";
                smokeTestOutDir = e.Args[++i];
            }
            else if (e.Args[i].Equals("--test-verify-leftovers", StringComparison.OrdinalIgnoreCase) && i + 1 < e.Args.Length)
            {
                mode = "verifyleftovers";
                smokeTestOutDir = e.Args[++i];
            }
            else if (e.Args[i].Equals("--resource-bench", StringComparison.OrdinalIgnoreCase) && i + 1 < e.Args.Length)
            {
                mode = "resourcebench";
                smokeTestOutDir = e.Args[++i];
            }
            else if (e.Args[i].Equals("--source", StringComparison.OrdinalIgnoreCase) && i + 1 < e.Args.Length)
            {
                initialSourceId = e.Args[++i];
            }
            else
            {
                extraArgs.Add(e.Args[i]);
            }
        }

        var win = new MainWindow(smokeTestOutDir, initialSourceId, mode, extraArgs.ToArray());
        MainWindow = win;
        win.Show();
    }
}
