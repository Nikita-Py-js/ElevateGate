using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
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

        public Task<int> LaunchAsync(AllowedProgram program, IReadOnlyList<string> parameters, uint targetSessionId)
        {
            return Task.Run(() =>
            {
                Log($"--- Старт запуска: {program.Path} в сессии {targetSessionId} ---");

                IntPtr currentProcessToken = IntPtr.Zero;
                IntPtr primaryToken = IntPtr.Zero;
                IntPtr envBlock = IntPtr.Zero;

                try
                {
                    if (!OpenProcessToken(Process.GetCurrentProcess().Handle, TOKEN_ALL_ACCESS, out currentProcessToken))
                    {
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "Ошибка OpenProcessToken.");
                    }

                    if (!DuplicateTokenEx(
                        currentProcessToken,
                        TOKEN_ALL_ACCESS,
                        IntPtr.Zero,
                        SECURITY_IMPERSONATION_LEVEL.SecurityIdentification,
                        TOKEN_TYPE.TokenPrimary,
                        out primaryToken))
                    {
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "Ошибка DuplicateTokenEx.");
                    }

                    if (!SetTokenInformation(primaryToken, TOKEN_INFORMATION_CLASS.TokenSessionId, ref targetSessionId, sizeof(uint)))
                    {
                        int err = Marshal.GetLastWin32Error();
                        Log($"ОШИБКА SetTokenInformation (TokenSessionId). Код: {err}");
                        throw new Win32Exception(err, "Не удалось установить SessionId для токена (убедитесь, что служба запущена от LocalSystem).");
                    }

                    string exePath = program.Path;
                    string cmdLine;
                    string workingDir = Path.GetDirectoryName(program.Path);
                    string ext = Path.GetExtension(program.Path).ToLowerInvariant();
                    string argsString = BuildSafeArguments(parameters);

                    if (ext == ".bat" || ext == ".cmd")
                    {
                        exePath = Path.Combine(Environment.SystemDirectory, "cmd.exe");
                        cmdLine = $"/c \"\"{program.Path}\"{argsString}\"";
                        Log("Обнаружен BAT/CMD-скрипт. Запуск через cmd.exe");
                    }
                    else if (ext == ".ps1")
                    {
                        string sysRoot = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                        exePath = Path.Combine(sysRoot, @"System32\WindowsPowerShell\v1.0\powershell.exe");
                        cmdLine = $"-NoProfile -ExecutionPolicy Bypass -File \"{program.Path}\"{argsString}";
                        Log("Обнаружен PowerShell-скрипт. Запуск через powershell.exe");
                    }
                    else
                    {
                        cmdLine = $"\"{program.Path}\"{argsString}";
                    }

                    CreateEnvironmentBlock(out envBlock, primaryToken, false);

                    var startupInfo = new STARTUPINFO
                    {
                        cb = Marshal.SizeOf(typeof(STARTUPINFO)),
                        lpDesktop = "winsta0\\default"
                    };

                    Log($"Вызов CreateProcessAsUser (Session: {targetSessionId}, Exe: {exePath}, Cmd: {cmdLine})...");

                    bool success = CreateProcessAsUser(
                        primaryToken,
                        exePath,
                        cmdLine,
                        IntPtr.Zero,
                        IntPtr.Zero,
                        false,
                        CREATE_UNICODE_ENVIRONMENT | CREATE_NEW_CONSOLE,
                        envBlock,
                        workingDir,
                        ref startupInfo,
                        out PROCESS_INFORMATION processInfo);

                    if (!success)
                    {
                        int err = Marshal.GetLastWin32Error();
                        Log($"ОШИБКА CreateProcessAsUser. Код: {err}");
                        throw new Win32Exception(err, "Ошибка при вызове CreateProcessAsUser.");
                    }

                    Log($"УСПЕХ! Процесс запущен. PID: {processInfo.dwProcessId}");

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
                    if (envBlock != IntPtr.Zero) DestroyEnvironmentBlock(envBlock);
                    if (primaryToken != IntPtr.Zero) CloseHandle(primaryToken);
                    if (currentProcessToken != IntPtr.Zero) CloseHandle(currentProcessToken);
                }
            });
        }

        private static string BuildSafeArguments(IReadOnlyList<string> parameters)
        {
            if (parameters == null || parameters.Count == 0)
                return string.Empty;

            var formatted = new List<string>(parameters.Count);

            foreach (var rawParam in parameters)
            {
                if (string.IsNullOrWhiteSpace(rawParam))
                    continue;

                int eqIndex = rawParam.IndexOf('=');
                if (eqIndex < 0)
                {
                    formatted.Add(rawParam.Trim());
                }
                else
                {
                    string key = rawParam.Substring(0, eqIndex).Trim();
                    string val = rawParam.Substring(eqIndex + 1);

                    if (val.IndexOfAny(new[] { ' ', '\t' }) >= 0)
                    {
                        formatted.Add($"{key}=\"{val}\"");
                    }
                    else
                    {
                        formatted.Add($"{key}={val}");
                    }
                }
            }

            return formatted.Count > 0 ? " " + string.Join(" ", formatted) : string.Empty;
        }

        #region Win32 API
        private const uint TOKEN_ALL_ACCESS = 0xF01FF;
        private const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;
        private const uint CREATE_NEW_CONSOLE = 0x00000010;

        private enum TOKEN_TYPE
        {
            TokenPrimary = 1,
            TokenImpersonation
        }

        private enum SECURITY_IMPERSONATION_LEVEL
        {
            SecurityAnonymous,
            SecurityIdentification,
            SecurityImpersonation,
            SecurityDelegation
        }

        private enum TOKEN_INFORMATION_CLASS
        {
            TokenSessionId = 12
        }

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

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr ProcessHandle, uint DesiredAccess, out IntPtr TokenHandle);

        [DllImport("advapi32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern bool DuplicateTokenEx(
            IntPtr hExistingToken,
            uint dwDesiredAccess,
            IntPtr lpTokenAttributes,
            SECURITY_IMPERSONATION_LEVEL ImpersonationLevel,
            TOKEN_TYPE TokenType,
            out IntPtr phNewToken);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool SetTokenInformation(
            IntPtr TokenHandle,
            TOKEN_INFORMATION_CLASS TokenInformationClass,
            ref uint TokenInformation,
            uint TokenInformationLength);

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