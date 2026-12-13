using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using ElevateGate.Config;
using ElevateGate.Crypto;
using ElevateGate.Shared;
using Microsoft.Win32.SafeHandles;

namespace ElevateGate.Pipe
{
    public sealed class PipeServer
    {
        private const int IoTimeoutMs = 5000;

        private static readonly char[] ForbiddenParamChars = new[]
        {
            '&', '|', ';', '>', '<', '`', '$', '%', '^', '(', ')', '"', '\'', '\r', '\n', '\0'
        };

        private readonly AppConfig _config;
        private readonly HashSet<string> _allowedSids;
        private readonly HashSet<string> _adminSids;
        private readonly ProcessLauncher _launcher;
        private readonly FieldProtector _protector;
        private readonly string _configPath;
        private readonly string _updateLock = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ElevateGate.lock");

        private readonly SemaphoreSlim _configLock = new SemaphoreSlim(1, 1);
        private readonly object _logLock = new object();

        public PipeServer(AppConfig config, FieldProtector protector, string configPath)
        {
            _config = config;
            _allowedSids = new HashSet<string>(config.AllowedUserSids ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
            _adminSids = new HashSet<string>(config.AdminUserSids ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
            _launcher = new ProcessLauncher();
            _protector = protector;
            _configPath = configPath;
            // Обновлятор получает монопольный доступ только между запросами.
            using (File.Open(_updateLock, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite)) { }
        }

        public async Task RunAsync(CancellationToken ct)
        {
            Log($"[INFO] Многопоточный сервер пайпов запущен и слушает '{_config.PipeName}'");

            while (!ct.IsCancellationRequested)
            {
                NamedPipeServerStream pipe = null;
                try
                {
                    pipe = CreatePipeServer(_config.PipeName);
                    await pipe.WaitForConnectionAsync(ct);

                    // Передаём подключившийся экземпляр пайпа в отдельный фоновый обработчик
                    // и сразу открываем следующий экземпляр для новых клиентов
                    var connectedPipe = pipe;
                    pipe = null;
                    _ = Task.Run(() => HandleWithUpdateLockAsync(connectedPipe, ct));
                }
                catch (OperationCanceledException)
                {
                    pipe?.Dispose();
                    break;
                }
                catch (Exception ex)
                {
                    pipe?.Dispose();
                    Log($"[ERROR] Ошибка в цикле ожидания подключения: {ex.Message}");
                    await Task.Delay(500, ct);
                }
            }
        }

        private async Task HandleWithUpdateLockAsync(NamedPipeServerStream pipe, CancellationToken ct)
        {
            using (pipe)
            {
                FileStream lease;
                try
                {
                    lease = File.Open(_updateLock, FileMode.Open, FileAccess.Read, FileShare.Read);
                }
                catch (IOException ex) when ((ex.HResult & 0xffff) == 32)
                {
                    Log("[INFO] Запрос отложен на время обновления службы.");
                    return;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    Log($"[ERROR] Не удалось открыть блокировку обновления: {ex.Message}");
                    return;
                }

                using (lease)
                    await HandleClientAsync(pipe, ct);
            }
        }

        private async Task HandleClientAsync(NamedPipeServerStream pipe, CancellationToken serverCt)
        {
            using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(serverCt))
            {
                timeoutCts.CancelAfter(IoTimeoutMs);
                var ct = timeoutCts.Token;

                PipeRequest request;
                try
                {
                    request = await PipeProtocol.ReadMessageAsync<PipeRequest>(pipe, ct);
                }
                catch (OperationCanceledException)
                {
                    if (!serverCt.IsCancellationRequested)
                        Log($"[WARN] Клиент отключен по таймауту чтения ({IoTimeoutMs} мс).");
                    return;
                }
                catch (Exception ex)
                {
                    Log($"[ERROR] Не удалось прочитать запрос от клиента: {ex.Message}");
                    return;
                }

                var (clientSid, isAdmin) = GetClientIdentity(pipe);
                bool isUserInWhitelist = clientSid != null && (_config.AllowAllUsers || _allowedSids.Contains(clientSid.Value) || isAdmin);

                // Проверяем, разрешён ли запуск этой конкретной программы без проверки SID
                bool skipSidForThisLaunch = false;
                if (!isUserInWhitelist && string.Equals(request.Command, "launch", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(request.Alias))
                {
                    await _configLock.WaitAsync(serverCt);
                    try
                    {
                        var prog = _config.AllowedPrograms.Find(p => p.Alias.Equals(request.Alias, StringComparison.OrdinalIgnoreCase));
                        if (prog != null && prog.SkipSidCheck)
                        {
                            skipSidForThisLaunch = true;
                        }
                    }
                    finally
                    {
                        _configLock.Release();
                    }
                }

                if (!isUserInWhitelist && !skipSidForThisLaunch)
                {
                    Log($"[WARN] Отклонено подключение. SID: {clientSid?.Value ?? "Unknown"}, Команда: {request.Command}");
                    try
                    {
                        var errResponse = new LaunchResponse
                        {
                            RequestId = request.RequestId,
                            Success = false,
                            ErrorCode = "Unauthorized",
                            Message = $"Ваш SID ({clientSid?.Value ?? "Unknown"}) не разрешен в конфигурации."
                        };
                        await PipeProtocol.WriteMessageAsync(pipe, errResponse, ct);
                    }
                    catch { }
                    return;
                }

                if (!GetNamedPipeClientSessionId(pipe.SafePipeHandle, out uint clientSessionId))
                {
                    Log($"[ERROR] Не удалось определить SessionId клиента: {Marshal.GetLastWin32Error()}");
                    return;
                }

                Log($"[INFO] Подключен SID: {clientSid?.Value ?? "Unknown"}, Admin: {isAdmin}, SkipSidCheck: {skipSidForThisLaunch}, Session: {clientSessionId}, Команда: {request.Command}");

                var response = await ProcessCommandAsync(request, clientSid, clientSessionId, isAdmin, serverCt);

                try
                {
                    using (var writeTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(serverCt))
                    {
                        writeTimeoutCts.CancelAfter(IoTimeoutMs);
                        await PipeProtocol.WriteMessageAsync(pipe, response, writeTimeoutCts.Token);
                    }
                }
                catch (OperationCanceledException)
                {
                    Log($"[WARN] Таймаут отправки ответа клиенту SID: {clientSid?.Value ?? "Unknown"}");
                }
                catch (Exception ex)
                {
                    Log($"[ERROR] Ошибка отправки ответа клиенту: {ex.Message}");
                }
            }
        }

        private async Task<LaunchResponse> ProcessCommandAsync(PipeRequest request, SecurityIdentifier sid, uint sessionId, bool isAdmin, CancellationToken ct)
        {
            string sidStr = sid?.Value ?? "Unknown";
            var response = new LaunchResponse
            {
                RequestId = request.RequestId,
                IsAdmin = isAdmin
            };

            try
            {
                switch ((request.Command ?? "").ToLowerInvariant())
                {
                    case "launch":
                        AllowedProgram programSnapshot = null;

                        await _configLock.WaitAsync(ct);
                        try
                        {
                            var found = _config.AllowedPrograms.Find(p => p.Alias.Equals(request.Alias, StringComparison.OrdinalIgnoreCase));
                            if (found != null)
                            {
                                programSnapshot = new AllowedProgram
                                {
                                    Alias = found.Alias,
                                    Path = found.Path,
                                    AllowedParameters = new List<string>(found.AllowedParameters ?? new List<string>()),
                                    RequiresElevation = found.RequiresElevation,
                                    Hash = found.Hash,
                                    SkipSidCheck = found.SkipSidCheck
                                };
                            }
                        }
                        finally
                        {
                            _configLock.Release();
                        }

                        if (programSnapshot == null)
                        {
                            response.Success = false;
                            response.ErrorCode = "AliasNotAllowed";
                            response.Message = $"Алиас '{request.Alias}' отсутствует в белом списке.";
                            Log($"[WARN] Отказ: алиас '{request.Alias}' не разрешен для SID: {sidStr}");
                            break;
                        }

                        // Проверка параметров (белый список ключей + защита от Command Injection)
                        bool paramsValid = true;
                        if (request.Parameters != null)
                        {
                            foreach (var param in request.Parameters)
                            {
                                if (string.IsNullOrWhiteSpace(param))
                                {
                                    paramsValid = false;
                                    break;
                                }

                                int eqIndex = param.IndexOf('=');
                                string key = (eqIndex >= 0 ? param.Substring(0, eqIndex) : param).Trim();
                                string value = eqIndex >= 0 ? param.Substring(eqIndex + 1) : null;

                                bool keyAllowed = programSnapshot.AllowedParameters.Exists(
                                    ap => ap.Equals(key, StringComparison.OrdinalIgnoreCase));

                                if (!keyAllowed)
                                {
                                    paramsValid = false;
                                    break;
                                }

                                if (value != null && !IsParameterValueSafe(value))
                                {
                                    paramsValid = false;
                                    Log($"[SECURITY] Обнаружена попытка Command Injection! SID={sidStr}, Alias={request.Alias}, Param={param}");
                                    break;
                                }
                            }
                        }

                        if (!paramsValid)
                        {
                            response.Success = false;
                            response.ErrorCode = "ParameterNotAllowed";
                            response.Message = "Переданы недопустимые или небезопасные параметры.";
                            break;
                        }

                        // Проверка хеша
                        if (!string.IsNullOrEmpty(programSnapshot.Hash))
                        {
                            if (!File.Exists(programSnapshot.Path))
                            {
                                response.Success = false;
                                response.ErrorCode = "FileNotFound";
                                response.Message = "Исполняемый файл был удален или перемещен!";
                                Log($"[SECURITY] Попытка запуска отсутствующего файла: {programSnapshot.Path}");
                                break;
                            }

                            try
                            {
                                string currentHash = ComputeFileHash(programSnapshot.Path);
                                if (currentHash != programSnapshot.Hash)
                                {
                                    response.Success = false;
                                    response.ErrorCode = "HashMismatch";
                                    response.Message = "ФАЙЛ БЫЛ ИЗМЕНЕН! Запуск заблокирован в целях безопасности.";
                                    Log($"[SECURITY] ОБНАРУЖЕНА ПОДМЕНА ФАЙЛА! Alias: {programSnapshot.Alias}, Ожидался: {programSnapshot.Hash}, Получен: {currentHash}");
                                    break;
                                }
                            }
                            catch (Exception ex)
                            {
                                response.Success = false;
                                response.ErrorCode = "HashError";
                                response.Message = "Ошибка чтения файла для проверки хеша.";
                                Log($"[ERROR] Не удалось вычислить хеш при запуске: {ex.Message}");
                                break;
                            }
                        }

                        int pid = await _launcher.LaunchAsync(programSnapshot, request.Parameters, sessionId);
                        response.Success = true;
                        response.ProcessId = pid;
                        response.Message = "Успешно запущено";
                        Log($"[AUDIT] УСПЕХ: SID={sidStr}, Session={sessionId}, Alias={request.Alias}, PID={pid}");
                        break;

                    case "list_programs":
                        await _configLock.WaitAsync(ct);
                        try
                        {
                            response.Success = true;
                            foreach (var p in _config.AllowedPrograms)
                            {
                                response.Programs.Add(new ProgramInfo
                                {
                                    Alias = p.Alias,
                                    Path = p.Path,
                                    HasHash = !string.IsNullOrEmpty(p.Hash),
                                    SkipSidCheck = p.SkipSidCheck
                                });
                            }
                        }
                        finally
                        {
                            _configLock.Release();
                        }
                        break;

                    case "add_program":
                        if (!isAdmin)
                        {
                            response.Success = false;
                            response.ErrorCode = "AccessDenied";
                            response.Message = "Недостаточно прав: добавлять программы может только администратор.";
                            Log($"[SECURITY] Попытка добавления программы без прав администратора! SID: {sidStr}");
                            break;
                        }

                        if (string.IsNullOrWhiteSpace(request.Alias) || string.IsNullOrWhiteSpace(request.NewPath))
                        {
                            response.Success = false;
                            response.Message = "Алиас или путь не могут быть пустыми.";
                            break;
                        }

                        string hash = null;
                        if (request.CheckHash)
                        {
                            if (!File.Exists(request.NewPath))
                            {
                                response.Success = false;
                                response.Message = "Указанный файл не найден. Невозможно вычислить хеш.";
                                Log($"[WARN] Попытка добавить несуществующий файл: {request.NewPath}");
                                break;
                            }

                            try
                            {
                                hash = ComputeFileHash(request.NewPath);
                                Log($"[INFO] Вычислен хеш для {request.NewPath}: {hash}");
                            }
                            catch (Exception ex)
                            {
                                response.Success = false;
                                response.Message = "Не удалось прочитать файл для вычисления хеша.";
                                Log($"[ERROR] Ошибка хеширования при добавлении: {ex.Message}");
                                break;
                            }
                        }

                        await _configLock.WaitAsync(ct);
                        try
                        {
                            if (_config.AllowedPrograms.Exists(p => p.Alias.Equals(request.Alias, StringComparison.OrdinalIgnoreCase)))
                            {
                                response.Success = false;
                                response.Message = "Программа с таким алиасом уже существует.";
                                break;
                            }

                            var newProg = new AllowedProgram
                            {
                                Alias = request.Alias,
                                Path = request.NewPath,
                                AllowedParameters = request.NewAllowedParameters ?? new List<string>(),
                                RequiresElevation = true,
                                Hash = hash,
                                SkipSidCheck = request.SkipSidCheck
                            };

                            _config.AllowedPrograms.Add(newProg);
                            AppConfigLoader.Save(_configPath, _config, _protector);

                            response.Success = true;
                            response.Message = "Программа добавлена.";
                            Log($"[AUDIT] Добавлена программа: Alias={request.Alias}, Hash={!string.IsNullOrEmpty(hash)}, SkipSidCheck={request.SkipSidCheck}, SID={sidStr}");
                        }
                        finally
                        {
                            _configLock.Release();
                        }
                        break;

                    case "delete_program":
                        if (!isAdmin)
                        {
                            response.Success = false;
                            response.ErrorCode = "AccessDenied";
                            response.Message = "Недостаточно прав: удалять программы может только администратор.";
                            Log($"[SECURITY] Попытка удаления программы без прав администратора! SID: {sidStr}");
                            break;
                        }

                        await _configLock.WaitAsync(ct);
                        try
                        {
                            var progToDelete = _config.AllowedPrograms.Find(p => p.Alias.Equals(request.Alias, StringComparison.OrdinalIgnoreCase));
                            if (progToDelete != null)
                            {
                                _config.AllowedPrograms.Remove(progToDelete);
                                AppConfigLoader.Save(_configPath, _config, _protector);

                                response.Success = true;
                                response.Message = "Программа успешно удалена.";
                                Log($"[AUDIT] Удалена программа: Alias={request.Alias}, SID={sidStr}");
                            }
                            else
                            {
                                response.Success = false;
                                response.Message = "Программа с таким алиасом не найдена.";
                            }
                        }
                        finally
                        {
                            _configLock.Release();
                        }
                        break;

                    default:
                        response.Success = false;
                        response.Message = "Неизвестная команда.";
                        break;
                }
            }
            catch (Exception ex)
            {
                response.Success = false;
                response.ErrorCode = "InternalError";
                response.Message = ex.Message;
                Log($"[ERROR] Ошибка обработки команды {request.Command}: {ex.Message}");
            }

            return response;
        }

        private static bool IsParameterValueSafe(string value)
        {
            return value.IndexOfAny(ForbiddenParamChars) < 0;
        }

        private string ComputeFileHash(string filePath)
        {
            using (var sha256 = SHA256.Create())
            using (var stream = File.OpenRead(filePath))
            {
                byte[] hash = sha256.ComputeHash(stream);
                return BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
            }
        }

        private static NamedPipeServerStream CreatePipeServer(string pipeName)
        {
            var security = new PipeSecurity();
            var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            security.AddAccessRule(new PipeAccessRule(system, PipeAccessRights.FullControl, AccessControlType.Allow));

            var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            security.AddAccessRule(new PipeAccessRule(admins, PipeAccessRights.FullControl, AccessControlType.Allow));

            var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
            security.AddAccessRule(new PipeAccessRule(users, PipeAccessRights.ReadWrite, AccessControlType.Allow));

            return new NamedPipeServerStream(
                pipeName,
                PipeDirection.InOut,
                NamedPipeServerStream.MaxAllowedServerInstances,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous,
                0,
                0,
                security);
        }

        private (SecurityIdentifier Sid, bool IsAdmin) GetClientIdentity(NamedPipeServerStream pipe)
        {
            try
            {
                SecurityIdentifier sid = null;
                bool isAdmin = false;

                pipe.RunAsClient(() =>
                {
                    using (var id = WindowsIdentity.GetCurrent())
                    {
                        sid = id.User;
                        var principal = new WindowsPrincipal(id);
                        var adminGroupSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);

                        isAdmin = (sid != null && _adminSids.Contains(sid.Value))
                                  || principal.IsInRole(WindowsBuiltInRole.Administrator)
                                  || (id.Groups != null && id.Groups.Contains(adminGroupSid));
                    }
                });

                return (sid, isAdmin);
            }
            catch (Exception ex)
            {
                Log($"[ERROR] Ошибка получения SID: {ex.Message}");
                return (null, false);
            }
        }

        private void Log(string msg)
        {
            try
            {
                lock (_logLock)
                {
                    var logDir = @"C:\ProgramData\ElevateGate\logs";
                    Directory.CreateDirectory(logDir);
                    var logFile = Path.Combine(logDir, "service.log");
                    File.AppendAllText(logFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {msg}\n");
                }
            }
            catch { }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetNamedPipeClientSessionId(SafePipeHandle Pipe, out uint ClientSessionId);
    }
}
