using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using ElevateGate.Config;

namespace ElevateGate.Pipe
{
    public class ProcessLauncher
    {
        private void Log(string msg)
        {
            try
            {
                var logDir = @"C:\ProgramData\ElevateGate\logs";
                Directory.CreateDirectory(logDir);
                File.AppendAllText(Path.Combine(logDir, "launcher.log"), $"{DateTime.Now:HH:mm:ss.fff} {msg}\n");
            }
            catch { }
        }

        public Task<int> LaunchAsync(AllowedProgram program, IReadOnlyList<string> parameters)
        {
            return Task.Run(() =>
            {
                Log($"--- Старт запуска: {program.Path} ---");

                // 1. Получаем ID активной консольной сессии (где сидит пользователь)
                uint sessionId = WTSGetActiveConsoleSessionId();
                if (sessionId == 0xFFFFFFFF)
                    throw new Exception("Не удалось определить активную сессию.");

                // 2. Получаем токен пользователя этой сессии
                Log($"Запрос токена пользователя для сессии {sessionId}...");
                if (!WTSQueryUserToken(sessionId, out IntPtr userToken))
                {
                    int err = Marshal.GetLastWin32Error();
                    Log($"ОШИБКА WTSQueryUserToken. Код: {err}");
                    throw new Win32Exception(err, "Не удалось получить токен пользователя.");
                }
                Log("Токен успешно получен.");

                try
                {
                    string exePath = program.Path;
                    string cmdLine = "";
                    string workingDir = Path.GetDirectoryName(program.Path);

                    string ext = Path.GetExtension(program.Path).ToLowerInvariant();
                    string argsString = parameters != null && parameters.Count > 0
                        ? " " + string.Join(" ", parameters)
                        : "";

                    // 3. Выбираем интерпретатор в зависимости от расширения
                    if (ext == ".bat" || ext == ".cmd")
                    {
                        exePath = Path.Combine(Environment.SystemDirectory, "cmd.exe");
                        cmdLine = $"/c \"{program.Path}\"{argsString}";
                        Log($"Обнаружен BAT-скрипт. Запуск через cmd.exe");
                    }
                    else if (ext == ".ps1")
                    {
                        string sysRoot = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                        exePath = Path.Combine(sysRoot, @"System32\WindowsPowerShell\v1.0\powershell.exe");

                        // -ExecutionPolicy Bypass нужен, чтобы запустить скрипт, даже если политика запрещает
                        // -NoProfile ускоряет запуск
                        cmdLine = $"-NoProfile -ExecutionPolicy Bypass -File \"{program.Path}\"{argsString}";
                        Log($"Обнаружен PowerShell-скрипт. Запуск через powershell.exe");
                    }
                    else
                    {
                        cmdLine = $"\"{program.Path}\"{argsString}";
                    }

                    // 4. Создаем блок окружения (чтобы у программы были переменные среды типа %APPDATA%)
                    CreateEnvironmentBlock(out IntPtr envBlock, userToken, false);

                    var startupInfo = new STARTUPINFO();
                    startupInfo.cb = Marshal.SizeOf(startupInfo);
                    startupInfo.lpDesktop = "winsta0\\default"; // Рабочий стол пользователя

                    Log($"Вызов CreateProcessAsUser (Exe: {exePath}, Cmd: {cmdLine})...");

                    // 5. Запускаем процесс
                    bool success = CreateProcessAsUser(
                        userToken,
                        exePath,
                        cmdLine,
                        IntPtr.Zero,
                        IntPtr.Zero,
                        false,
                        CREATE_UNICODE_ENVIRONMENT,
                        envBlock,
                        workingDir,
                        ref startupInfo,
                        out PROCESS_INFORMATION processInfo);

                    if (envBlock != IntPtr.Zero) DestroyEnvironmentBlock(envBlock);

                    if (!success)
                    {
                        int err = Marshal.GetLastWin32Error();
                        Log($"ОШИБКА CreateProcessAsUser. Код: {err}");
                        throw new Win32Exception(err, "Ошибка при вызове CreateProcessAsUser.");
                    }

                    Log($"УСПЕХ! Процесс запущен. PID: {processInfo.dwProcessId}");

                    // Закрываем хендлы, чтобы не было утечек памяти
                    CloseHandle(processInfo.hProcess);
                    CloseHandle(processInfo.hThread);

                    return processInfo.dwProcessId;
                }
                catch (Exception ex)
                {
                    Log($"Исключение в лаунчере: {ex.Message}");
                    throw;
                }
                finally
                {
                    CloseHandle(userToken);
                    Log("Хендл токена закрыт.");
                }
            });
        }

        #region Win32 API
        private const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct STARTUPINFO
        {
            public int cb;
            public string lpReserved;
            public string lpDesktop;
            public string lpTitle;
            public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
            public short wShowWindow, cbReserved2;
            public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_INFORMATION
        {
            public IntPtr hProcess, hThread;
            public int dwProcessId, dwThreadId;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WTSGetActiveConsoleSessionId();

        [DllImport("wtsapi32.dll", SetLastError = true)]
        private static extern bool WTSQueryUserToken(uint sessionId, out IntPtr Token);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CreateProcessAsUser(
            IntPtr hToken,
            string lpApplicationName,
            string lpCommandLine,
            IntPtr lpProcessAttributes,
            IntPtr lpThreadAttributes,
            bool bInheritHandles,
            uint dwCreationFlags,
            IntPtr lpEnvironment,
            string lpCurrentDirectory,
            ref STARTUPINFO lpStartupInfo,
            out PROCESS_INFORMATION lpProcessInformation);

        [DllImport("userenv.dll", SetLastError = true)]
        private static extern bool CreateEnvironmentBlock(out IntPtr lpEnvironment, IntPtr hToken, bool bInherit);

        [DllImport("userenv.dll", SetLastError = true)]
        private static extern bool DestroyEnvironmentBlock(IntPtr lpEnvironment);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);
        #endregion
    }
}