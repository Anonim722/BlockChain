using System.Text.Json;
using BlockChain_1.Models;

namespace BlockChain_1.Service
{
    //Збереження гаманців (ключів) у файл
    public class WalletStorage
    {
        private readonly string _path;

        public WalletStorage(string path)
        {
            _path = path;
        }

        //Запис у файлі. Адресу НЕ зберігаємо — її завжди можна обчислити з публічного ключа
        public class WalletRecord
        {
            public string Name { get; set; } = string.Empty;
            public string PublicKey { get; set; } = string.Empty;    //Base64
            public string PrivateKey { get; set; } = string.Empty;   //Base64
        }

        public void Save(IEnumerable<Wallet> wallets)
        {
            var records = wallets.Select(w => new WalletRecord
            {
                Name = w.Name,
                PublicKey = Convert.ToBase64String(w.PublicKey),
                PrivateKey = Convert.ToBase64String(w.ExportPrivateKey())
            }).ToList();

            try
            {
                File.WriteAllText(_path, JsonSerializer.Serialize(records,
                    new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Console.WriteLine($"[Storage] Не вдалося зберегти гаманці: {ex.Message}");
            }
        }

        public List<Wallet> Load()
        {
            if (!File.Exists(_path))
            {
                return new List<Wallet>();
            }

            try
            {
                var records = JsonSerializer.Deserialize<List<WalletRecord>>(File.ReadAllText(_path))
                              ?? new List<WalletRecord>();

                return records.Select(r =>
                {
                    var publicKey = Convert.FromBase64String(r.PublicKey);
                    return new Wallet(r.Name, WalletService.GetAddress(publicKey),
                                      publicKey, Convert.FromBase64String(r.PrivateKey));
                }).ToList();
            }
            catch (Exception ex) when (ex is JsonException || ex is FormatException || ex is IOException)
            {
                Console.WriteLine($"[Storage] Файл гаманців пошкоджено: {ex.Message}");
                return new List<Wallet>();
            }
        }
    }
}