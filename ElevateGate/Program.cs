using System;
using System.Configuration.Install;
using System.Reflection;
using System.ServiceProcess;

namespace ElevateGate
{
    static class Program
    {
        static void Main(string[] args)
        {
            if (Environment.UserInteractive)
            {
                // Обработка команд установки/удаления
                if (args.Length > 0)
                {
                    if (args[0] == "-install")
                    {
                        ManagedInstallerClass.InstallHelper(new string[] { Assembly.GetExecutingAssembly().Location });
                        Console.WriteLine("Служба успешно установлена! Теперь запустите: sc start ElevateGate");
                        Console.ReadLine();
                        return;
                    }
                    if (args[0] == "-uninstall")
                    {
                        try
                        {
                            ManagedInstallerClass.InstallHelper(new string[] { "/u", Assembly.GetExecutingAssembly().Location });
                            Console.WriteLine("Служба успешно удалена.");
                        }
                        catch (Exception ex)
                        {
                            Console.WriteLine("Ошибка удаления: " + ex.Message);
                        }
                        Console.ReadLine();
                        return;
                    }
                }

                // Режим консоли для отладки
                Console.WriteLine("=== ElevateGate (Консольный режим) ===");
                var service = new Service1();
                var onStart = typeof(Service1).GetMethod("OnStart", BindingFlags.NonPublic | BindingFlags.Instance);
                onStart?.Invoke(service, new object[] { args });

                Console.WriteLine("Служба запущена. Нажмите Enter для остановки.");
                Console.ReadLine();

                var onStop = typeof(Service1).GetMethod("OnStop", BindingFlags.NonPublic | BindingFlags.Instance);
                onStop?.Invoke(service, null);
            }
            else
            {
                // Режим службы Windows
                ServiceBase.Run(new ServiceBase[] { new Service1() });
            }
        }
    }
}