using System.Text.Json;

namespace BlockChain_1.Service
{
    //Збереження ланцюга у JSON-файл і читання після перезапуску
    public class ChainStorage
    {
        private readonly string _path;
        private readonly object _fileLock = new object();   //зберігати можуть і меню, і мережа

        public ChainStorage(string path)
        {
            _path = path;
        }

        public bool Exists => File.Exists(_path);
        public string FullPath => Path.GetFullPath(_path);

        //Атомарний запис: спочатку в .tmp, потім заміна. Збій посередині не зіпсує старий файл
        public void Save(List<Block> chain)
        {
            lock (_fileLock)
            {
                try
                {
                    var json = JsonSerializer.Serialize(chain);
                    var temp = _path + ".tmp";
                    File.WriteAllText(temp, json);
                    File.Move(temp, _path, overwrite: true);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    Console.WriteLine($"[Storage] Не вдалося зберегти ланцюг: {ex.Message}");
                }
            }
        }

        //Тільки читає. Перевіряти ланцюг — справа BlockChain.RestoreChain
        public (List<Block>? chain, string error) Load()
        {
            if (!File.Exists(_path))
            {
                return (null, "файлу ще немає (перший запуск)");
            }

            try
            {
                var chain = JsonSerializer.Deserialize<List<Block>>(File.ReadAllText(_path));
                return chain == null || chain.Count == 0
                    ? (null, "файл порожній")
                    : (chain, string.Empty);
            }
            catch (JsonException ex)
            {
                return (null, $"файл пошкоджено (некоректний JSON): {ex.Message}");
            }
            catch (IOException ex)
            {
                return (null, $"не вдалося прочитати файл: {ex.Message}");
            }
        }

        //Пошкоджений файл не видаляємо, а відкладаємо в .bad — щоб не перезаписати і можна було подивитися
        public void Quarantine()
        {
            try
            {
                File.Move(_path, _path + ".bad", overwrite: true);
                Console.WriteLine($"[Storage] Пошкоджений файл перейменовано на {Path.GetFileName(_path)}.bad");
            }
            catch (IOException)
            {
                //не вдалося — не страшно, при наступному збереженні файл перезапишеться
            }
        }
    }
}