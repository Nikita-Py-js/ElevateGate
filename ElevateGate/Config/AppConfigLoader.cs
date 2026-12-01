лагаешь using System.IO;
using System.Text;
using System.Text.Json;
using ElevateGate.Crypto;

namespace ElevateGate.Config
{
    public static class AppConfigLoader
    {
        private static readonly JsonSerializerOptions Options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping // Чтобы кириллица не превращалась в \u0410\u0411...
        };

        public static AppConfig Load(string configPath, FieldProtector protector)
        {
            if (!File.Exists(configPath)) throw new FileNotFoundException("Config not found", configPath);

            // Читаем строго как UTF-8
            var json = File.ReadAllText(configPath, Encoding.UTF8);
            var cfg = JsonSerializer.Deserialize<AppConfig>(json, Options);

            foreach (var p in cfg.AllowedPrograms) p.Path = protector.UnprotectOrPlain(p.Path);
            return cfg;
        }

        public static void Save(string configPath, AppConfig config, FieldProtector protector)
        {
            var snapshot = JsonSerializer.Deserialize<AppConfig>(JsonSerializer.Serialize(config, Options), Options);
            foreach (var p in snapshot.AllowedPrograms)
            {
                if (!protector.IsProtected(p.Path)) p.Path = protector.Protect(p.Path);
            }

            var json = JsonSerializer.Serialize(snapshot, Options);

            // Пишем строго в UTF-8 (без BOM)
            File.WriteAllText(configPath, json, new UTF8Encoding(false));
        }
    }
}