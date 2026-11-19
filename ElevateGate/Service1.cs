using System;
using System.IO;
using System.ServiceProcess;
using System.Threading;
using System.Threading.Tasks;
using ElevateGate.Config;
using ElevateGate.Crypto;
using ElevateGate.Pipe;

namespace ElevateGate
{
    public partial class Service1 : ServiceBase
    {
        private CancellationTokenSource _cts;
        private Task _pipeTask;

        public Service1()
        {
            InitializeComponent();
        }

        protected override void OnStart(string[] args)
        {
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ElevateGate");
            var configPath = Path.Combine(root, "config.json");
            var keyPath = Path.Combine(root, "secrets.key");
            var logDir = Path.Combine(root, "logs");

            // 1. Создаем все необходимые папки
            Directory.CreateDirectory(root);
            Directory.CreateDirectory(logDir);

            var logPath = Path.Combine(logDir, "service.log");
            File.AppendAllText(logPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [START] Служба запускается...\n");

            try
            {
                var keyStore = new SecretKeyStore(keyPath);
                var protector = new FieldProtector(keyStore.GetOrCreateKey());

                if (!File.Exists(configPath))
                {
                    var cfg = new AppConfig();
                    cfg.AllowedUserSids.Add("S-1-5-18");
                    //cfg.AllowedPrograms.Add(new AllowedProgram { Alias = "notepad", Path = @"C:\Windows\System32\notepad.exe" });
                    AppConfigLoader.Save(configPath, cfg, protector);
                    File.AppendAllText(logPath, $"[CONFIG] Создан новый файл конфигурации.\n");
                }

                var config = AppConfigLoader.Load(configPath, protector);

                _cts = new CancellationTokenSource();
                var pipeServer = new PipeServer(config, protector, configPath);
                _pipeTask = Task.Run(() => pipeServer.RunAsync(_cts.Token));

                File.AppendAllText(logPath, $"[START] Служба успешно запущена. Пайп: {config.PipeName}\n");
                Console.WriteLine("[СЛУЖБА] Успешно запущена.");
            }
            catch (Exception ex)
            {
                File.AppendAllText(logPath, $"[FATAL] Ошибка при запуске: {ex.Message}\n{ex.StackTrace}\n");
                throw;
            }
        }

        protected override void OnStop()
        {
            _cts?.Cancel();
            try { _pipeTask?.Wait(3000); } catch { }
        }
    }
}