using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using ElevateGate.Config;
using ElevateGate.Crypto;
using ElevateGate.Shared;

namespace ElevateGate.Pipe
{
    public sealed class PipeServer
    {
        private readonly AppConfig _config;
        private readonly HashSet<string> _allowedSids;
        private readonly ProcessLauncher _launcher;
        private readonly FieldProtector _protector;
        private readonly string _configPath;

        public PipeServer(AppConfig config, FieldProtector protector, string configPath)
        {
            _config = config;
            _allowedSids = new HashSet<string>(config.AllowedUserSids, StringComparer.OrdinalIgnoreCase);
            _launcher = new ProcessLauncher();
            _protector = protector;
            _configPath = configPath;
        }

        public async Task RunAsync(CancellationToken ct)
        {
            Log($"[INFO] Сервер пайпов запущен и слушает '{_config.PipeName}'");

            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await AcceptOneAsync(ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Log($"[ERROR] Ошибка в цикле пайпа: {ex.Message}");
                    await Task.Delay(1000);
                }
            }
        }

        private async Task AcceptOneAsync(CancellationToken ct)
        {
            using (var pipe = CreatePipeServer(_config.PipeName))
            {
                await Task.Run(() => pipe.WaitForConnection(), ct);

                PipeRequest request;
                try
                {
                    request = await PipeProtocol.ReadMessageAsync<PipeRequest>(pipe, ct);
                }
                catch (Exception ex)
                {
                    Log($"[ERROR] Не удалось прочитать запрос от клиента: {ex.Message}");
                    return;
                }

                var clientSid = GetClientSid(pipe);
                if (clientSid == null || !_allowedSids.Contains(clientSid.Value))
                {
                    Log($"[WARN] Отклонено подключение. SID: {clientSid?.Value ?? "Unknown"}");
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

                Log($"[INFO] Подключен SID: {clientSid.Value}, Команда: {request.Command}");

                var response = await ProcessCommandAsync(request, clientSid);

                try
                {
                    await PipeProtocol.WriteMessageAsync(pipe, response, ct);
                }
                catch (Exception ex)
                {
                    Log($"[ERROR] Ошибка отправки ответа клиенту: {ex.Message}");
                }
            }
        }

        private async Task<LaunchResponse> ProcessCommandAsync(PipeRequest request, SecurityIdentifier sid)
        {
            var response = new LaunchResponse { RequestId = request.RequestId };

            try
            {
                switch (request.Command.ToLower())
                {
                    case "launch":
                        var program = _config.AllowedPrograms.Find(p => p.Alias.Equals(request.Alias, StringComparison.OrdinalIgnoreCase));
                        if (program == null)
                        {
                            response.Success = false;
                            response.ErrorCode = "AliasNotAllowed";
                            response.Message = $"Алиас '{request.Alias}' отсутствует в белом списке.";
                            Log($"[WARN] Отказ: алиас '{request.Alias}' не разрешен для SID: {sid.Value}");
                        }
                        else
                        {
                            // Проверка параметров
                            bool paramsValid = true;
                            if (request.Parameters != null)
                            {
                                foreach (var param in request.Parameters)
                                {
                                    var key = param.Split('=')[0].Trim();
                                    if (!program.AllowedParameters.Contains(key))
                                    {
                                        paramsValid = false;
                                        break;
                                    }
                                }
                            }

                            if (!paramsValid)
                            {
                                response.Success = false;
                                response.ErrorCode = "ParameterNotAllowed";
                                response.Message = "Переданы недопустимые параметры.";
                            }
                            else
                            {
                                // ПРОВЕРКА ХЕША
                                if (!string.IsNullOrEmpty(program.Hash))
                                {
                                    if (!File.Exists(program.Path))
                                    {
                                        response.Success = false;
                                        response.ErrorCode = "FileNotFound";
                                        response.Message = "Исполняемый файл был удален или перемещен!";
                                        Log($"[SECURITY] Попытка запуска отсутствующего файла: {program.Path}");
                                        break;
                                    }

                                    try
                                    {
                                        string currentHash = ComputeFileHash(program.Path);
                                        if (currentHash != program.Hash)
                                        {
                                            response.Success = false;
                                            response.ErrorCode = "HashMismatch";
                                            response.Message = "ФАЙЛ БЫЛ ИЗМЕНЕН! Запуск заблокирован в целях безопасности.";
                                            Log($"[SECURITY] ОБНАРУЖЕНА ПОДМЕНА ФАЙЛА! Alias: {program.Alias}, Ожидался: {program.Hash}, Получен: {currentHash}");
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

                                // Запускаем, если проверки пройдены
                                int pid = await _launcher.LaunchAsync(program, request.Parameters);
                                response.Success = true;
                                response.ProcessId = pid;
                                response.Message = "Успешно запущено";
                                Log($"[AUDIT] УСПЕХ: SID={sid.Value}, Alias={request.Alias}, PID={pid}");
                            }
                        }
                        break;

                    case "list_programs":
                        response.Success = true;
                        foreach (var p in _config.AllowedPrograms)
                        {
                            response.Programs.Add(new ProgramInfo
                            {
                                Alias = p.Alias,
                                Path = p.Path,
                                HasHash = !string.IsNullOrEmpty(p.Hash)
                            });
                        }
                        break;

                    case "add_program":
                        if (string.IsNullOrWhiteSpace(request.Alias) || string.IsNullOrWhiteSpace(request.NewPath))
                        {
                            response.Success = false;
                            response.Message = "Алиас или путь не могут быть пустыми.";
                        }
                        else
                        {
                            if (_config.AllowedPrograms.Exists(p => p.Alias.Equals(request.Alias, StringComparison.OrdinalIgnoreCase)))
                            {
                                response.Success = false;
                                response.Message = "Программа с таким алиасом уже существует.";
                            }
                            else
                            {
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

                                var newProg = new AllowedProgram
                                {
                                    Alias = request.Alias,
                                    Path = request.NewPath,
                                    AllowedParameters = request.NewAllowedParameters ?? new List<string>(),
                                    RequiresElevation = true,
                                    Hash = hash
                                };

                                _config.AllowedPrograms.Add(newProg);
                                AppConfigLoader.Save(_configPath, _config, _protector);

                                response.Success = true;
                                response.Message = "Программа добавлена.";
                                Log($"[AUDIT] Добавлена программа: Alias={request.Alias}, Hash={!string.IsNullOrEmpty(hash)}, SID={sid.Value}");
                            }
                        }
                        break;

                    case "delete_program":
                        var progToDelete = _config.AllowedPrograms.Find(p => p.Alias.Equals(request.Alias, StringComparison.OrdinalIgnoreCase));
                        if (progToDelete != null)
                        {
                            _config.AllowedPrograms.Remove(progToDelete);
                            AppConfigLoader.Save(_configPath, _config, _protector);

                            response.Success = true;
                            response.Message = "Программа успешно удалена.";
                            Log($"[AUDIT] Удалена программа: Alias={request.Alias}, SID={sid.Value}");
                        }
                        else
                        {
                            response.Success = false;
                            response.Message = "Программа с таким алиасом не найдена.";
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
                pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.None, 0, 0, security);
        }

        private SecurityIdentifier GetClientSid(NamedPipeServerStream pipe)
        {
            try
            {
                SecurityIdentifier sid = null;
                pipe.RunAsClient(() =>
                {
                    using (var id = WindowsIdentity.GetCurrent())
                    {
                        sid = id.User;
                    }
                });
                return sid;
            }
            catch (Exception ex)
            {
                Log($"[ERROR] Ошибка получения SID: {ex.Message}");
                return null;
            }
        }

        private void Log(string msg)
        {
            try
            {
                var logDir = @"C:\ProgramData\ElevateGate\logs";
                Directory.CreateDirectory(logDir);
                var logFile = Path.Combine(logDir, "service.log");
                File.AppendAllText(logFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {msg}\n");
            }
            catch { }
        }
    }
}