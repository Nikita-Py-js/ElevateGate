using System.ComponentModel;
using System.Configuration.Install;
using System.ServiceProcess;

namespace ElevateGate
{
    [RunInstaller(true)]
    public partial class ProjectInstaller : Installer
    {
        private ServiceProcessInstaller serviceProcessInstaller1;
        private ServiceInstaller serviceInstaller1;

        public ProjectInstaller()
        {
            InitializeComponent();

            // 1. Настройка учетной записи (LocalSystem дает права на запуск программ)
            serviceProcessInstaller1 = new ServiceProcessInstaller
            {
                Account = ServiceAccount.LocalSystem
            };

            // 2. Настройка самой службы
            serviceInstaller1 = new ServiceInstaller
            {
                ServiceName = "ElevateGate",
                DisplayName = "ElevateGate Service",
                Description = "Служба для безопасного запуска приложений с повышенными правами",
                StartType = ServiceStartMode.Automatic
            };

            // Добавляем установщики в коллекцию
            Installers.Add(serviceProcessInstaller1);
            Installers.Add(serviceInstaller1);
        }

        // Пустой метод, так как мы настраиваем всё в конструкторе
        private void InitializeComponent() { }
    }
}