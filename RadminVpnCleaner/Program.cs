using System.Diagnostics;
using System.Security.Principal;
using Microsoft.Win32;

Console.OutputEncoding = System.Text.Encoding.UTF8;

if (!IsAdministrator())
{
    RelaunchAsAdmin();
    return;
}

WriteInfo("Запуск очистки Radmin VPN...");
KillRadminProcesses();
StopAndDeleteRadminServices();
RunUninstallersFromRegistry();
RemoveKnownRegistryKeys();
DeleteKnownDirectories();
DeleteKnownFiles();
DeleteRadminFromUserProfiles();

WriteSuccess("Radmin VPN полностью удалена.");
WriteInfo("Нажмите любую клавишу для выхода...");
Console.ReadKey(true);

static bool IsAdministrator()
{
    using var identity = WindowsIdentity.GetCurrent();
    var principal = new WindowsPrincipal(identity);
    return principal.IsInRole(WindowsBuiltInRole.Administrator);
}

static void RelaunchAsAdmin()
{
    try
    {
        var exePath = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName;
        if (string.IsNullOrWhiteSpace(exePath))
        {
            WriteError("Не удалось определить путь к исполняемому файлу.");
            return;
        }

        var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = exePath,
                UseShellExecute = true,
                Verb = "runas"
            }
        };

        process.Start();
    }
    catch (Exception ex)
    {
        WriteError($"Не удалось перезапустить программу с правами администратора: {ex.Message}");
        WriteInfo("Нажмите любую клавишу для выхода...");
        Console.ReadKey(true);
    }
}

static void KillRadminProcesses()
{
    WriteInfo("Остановка процессов Radmin...");
    foreach (var process in Process.GetProcesses())
    {
        try
        {
            if (process.ProcessName.Contains("radmin", StringComparison.OrdinalIgnoreCase) ||
                process.ProcessName.Contains("rvpn", StringComparison.OrdinalIgnoreCase))
            {
                WriteAction($"Процесс остановлен: {process.ProcessName} (PID {process.Id})");
                process.Kill(entireProcessTree: true);
                process.WaitForExit(5000);
            }
        }
        catch
        {
            // Пропускаем процессы, к которым нет доступа.
        }
    }
}

static void StopAndDeleteRadminServices()
{
    WriteInfo("Удаление служб Radmin...");
    var serviceNames = new[]
    {
        "RAdminVPN",
        "RadminVPN",
        "rvpn"
    };

    foreach (var serviceName in serviceNames)
    {
        RunCommand("sc.exe", $"stop \"{serviceName}\"");
        RunCommand("sc.exe", $"delete \"{serviceName}\"");
    }
}

static void RunUninstallersFromRegistry()
{
    WriteInfo("Запуск деинсталляторов из реестра...");

    var roots = new[]
    {
        Registry.LocalMachine,
        Registry.CurrentUser
    };

    var uninstallPaths = new[]
    {
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
        @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
    };

    foreach (var root in roots)
    {
        foreach (var uninstallPath in uninstallPaths)
        {
            using var uninstallKey = root.OpenSubKey(uninstallPath, writable: false);
            if (uninstallKey == null)
                continue;

            foreach (var subName in uninstallKey.GetSubKeyNames())
            {
                using var appKey = uninstallKey.OpenSubKey(subName, writable: false);
                var displayName = appKey?.GetValue("DisplayName")?.ToString() ?? string.Empty;
                var uninstallCmd = appKey?.GetValue("UninstallString")?.ToString() ?? string.Empty;

                if (!displayName.Contains("radmin vpn", StringComparison.OrdinalIgnoreCase) &&
                    !uninstallCmd.Contains("radmin", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (string.IsNullOrWhiteSpace(uninstallCmd))
                    continue;

                var cmd = NormalizeUninstallCommand(uninstallCmd);
                if (cmd == null)
                    continue;

                WriteAction($"Запуск деинсталлятора: {cmd.Value.fileName} {cmd.Value.arguments}");
                RunCommand(cmd.Value.fileName, cmd.Value.arguments);
            }
        }
    }
}

static (string fileName, string arguments)? NormalizeUninstallCommand(string uninstallString)
{
    var trimmed = uninstallString.Trim();

    if (trimmed.StartsWith("\""))
    {
        var endQuote = trimmed.IndexOf('"', 1);
        if (endQuote > 1)
        {
            var fileName = trimmed[1..endQuote];
            var arguments = trimmed[(endQuote + 1)..].Trim();
            if (!arguments.Contains("/quiet", StringComparison.OrdinalIgnoreCase) &&
                !arguments.Contains("/qn", StringComparison.OrdinalIgnoreCase))
            {
                arguments = $"{arguments} /quiet".Trim();
            }
            return (fileName, arguments);
        }
    }

    var firstSpace = trimmed.IndexOf(' ');
    if (firstSpace > 0)
    {
        var fileName = trimmed[..firstSpace];
        var arguments = trimmed[(firstSpace + 1)..];
        if (!arguments.Contains("/quiet", StringComparison.OrdinalIgnoreCase) &&
            !arguments.Contains("/qn", StringComparison.OrdinalIgnoreCase))
        {
            arguments = $"{arguments} /quiet";
        }
        return (fileName, arguments);
    }

    return (trimmed, "/quiet");
}

static void RemoveKnownRegistryKeys()
{
    WriteInfo("Удаление ключей реестра Radmin...");

    var keys = new[]
    {
        (RegistryHive.LocalMachine, @"SOFTWARE\Famatech\RadminVPN"),
        (RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\Famatech\RadminVPN"),
        (RegistryHive.CurrentUser, @"SOFTWARE\Famatech\RadminVPN")
    };

    foreach (var (hive, path) in keys)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Default);
            baseKey.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
            WriteAction($"Ключ удален: {hive}\\{path}");
        }
        catch (Exception ex)
        {
            WriteError($"Ошибка удаления ключа {hive}\\{path}: {ex.Message}");
        }
    }
}

static void DeleteKnownDirectories()
{
    WriteInfo("Удаление каталогов Radmin...");

    var paths = new List<string?>
    {
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Radmin VPN"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Radmin VPN"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Famatech", "Radmin VPN"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Radmin VPN"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Radmin VPN"),
    };

    foreach (var path in paths.Where(p => !string.IsNullOrWhiteSpace(p)))
    {
        DeleteDirectory(path!);
    }
}

static void DeleteRadminFromUserProfiles()
{
    WriteInfo("Очистка профилей пользователей...");

    var usersRoot = @"C:\Users";
    if (!Directory.Exists(usersRoot))
        return;

    foreach (var userDir in Directory.GetDirectories(usersRoot))
    {
        var localPath = Path.Combine(userDir, "AppData", "Local", "Radmin VPN");
        var roamingPath = Path.Combine(userDir, "AppData", "Roaming", "Radmin VPN");
        DeleteDirectory(localPath);
        DeleteDirectory(roamingPath);
    }
}

static void DeleteKnownFiles()
{
    WriteInfo("Удаление отдельных файлов Radmin...");

    var files = new[]
    {
        @"C:\Windows\System32\drivers\rvpn.sys",
        @"C:\Windows\System32\rvpn.dll"
    };

    foreach (var file in files)
    {
        DeleteFile(file);
    }
}

static void DeleteDirectory(string path)
{
    try
    {
        if (!Directory.Exists(path))
            return;

        foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
        {
            try
            {
                var attributes = File.GetAttributes(file);
                if ((attributes & FileAttributes.ReadOnly) != 0)
                {
                    File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
                }

                File.Delete(file);
                WriteAction($"Файл удален: {file}");
            }
            catch (Exception ex)
            {
                WriteError($"Ошибка удаления файла {file}: {ex.Message}");
            }
        }

        foreach (var dir in Directory.EnumerateDirectories(path, "*", SearchOption.AllDirectories)
                     .OrderByDescending(d => d.Length))
        {
            try
            {
                Directory.Delete(dir, recursive: false);
                WriteAction($"Папка удалена: {dir}");
            }
            catch
            {
                // Пропускаем, удалим вместе с корнем.
            }
        }

        Directory.Delete(path, recursive: true);
        WriteAction($"Папка удалена: {path}");
    }
    catch (Exception ex)
    {
        WriteError($"Ошибка удаления папки {path}: {ex.Message}");
    }
}

static void DeleteFile(string path)
{
    try
    {
        if (!File.Exists(path))
            return;

        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReadOnly) != 0)
        {
            File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
        }

        File.Delete(path);
        WriteAction($"Файл удален: {path}");
    }
    catch (Exception ex)
    {
        WriteError($"Ошибка удаления файла {path}: {ex.Message}");
    }
}

static void RunCommand(string fileName, string arguments)
{
    try
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            }
        };

        process.Start();
        process.WaitForExit(15000);

        var stdOut = process.StandardOutput.ReadToEnd();
        var stdErr = process.StandardError.ReadToEnd();

        if (!string.IsNullOrWhiteSpace(stdOut))
        {
            WriteInfo(stdOut.Trim());
        }

        if (!string.IsNullOrWhiteSpace(stdErr))
        {
            WriteError(stdErr.Trim());
        }
    }
    catch (Exception ex)
    {
        WriteError($"Ошибка запуска команды '{fileName} {arguments}': {ex.Message}");
    }
}

static void WriteInfo(string message) => Console.WriteLine($"[INFO] {message}");
static void WriteAction(string message) => Console.WriteLine($"[DEL]  {message}");
static void WriteError(string message) => Console.WriteLine($"[ERR]  {message}");
static void WriteSuccess(string message) => Console.WriteLine($"[OK]   {message}");
