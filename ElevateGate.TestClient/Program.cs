using System;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using ElevateGate.Shared;

namespace ElevateGate.TestClient
{
    class Program
    {
        static async Task Main(string[] args)
        {
            Console.WriteLine("=== Тестовый клиент ElevateGate ===");
            Console.WriteLine("Подключение к службе...");

            // Подключаемся к пайпу "ElevateGatePipe"
            using (var client = new NamedPipeClientStream(".", "ElevateGatePipe", PipeDirection.InOut, PipeOptions.Asynchronous))
            {
                try
                {
                    // Ждем подключения 3 секунды
                    await client.ConnectAsync(3000);
                }
                catch (TimeoutException)
                {
                    Console.WriteLine("ОШИБКА: Не удалось подключиться. Служба запущена?");
                    Console.ReadLine();
                    return;
                }

                // Формируем запрос на запуск notepad
                var request = new LaunchRequest { Alias = "notepad" };

                Console.WriteLine($"Отправка запроса на запуск: {request.Alias}...");
                await PipeProtocol.WriteMessageAsync(client, request, CancellationToken.None);

                // Ждем ответ
                var response = await PipeProtocol.ReadMessageAsync<LaunchResponse>(client, CancellationToken.None);

                Console.WriteLine("\n=== ОТВЕТ СЛУЖБЫ ===");
                Console.WriteLine($"Успех:   {response.Success}");
                Console.WriteLine($"PID:     {response.ProcessId}");
                Console.WriteLine($"Ошибка:  {response.ErrorCode}");
                Console.WriteLine($"Сообщение: {response.Message}");
            }

            Console.WriteLine("\nНажмите Enter для выхода...");
            Console.ReadLine();
        }
    }
}