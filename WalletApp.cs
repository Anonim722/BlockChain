using System.Globalization;
using BlockChain_1.Models;
using BlockChain_1.Service;

namespace BlockChain_1
{
    //Користувацьке меню гаманця: створення, вибір, переказ, баланс, історія, стан мережі
    public class WalletApp
    {
        private readonly BlockChain _chain;
        private readonly WalletManager _wallets;
        private readonly TransactionService _transactionService;
        private readonly TransactionVerificationCenter _center;
        private readonly BlockChainDisplayService _display;
        private readonly WalletDisplayService _walletDisplay;
        private readonly P2pService? _p2p;   //null — звичайний режим без мережі

        //Активний гаманець: від його імені робляться перекази та майнінг
        public Wallet? Active { get; private set; }

        public WalletApp(BlockChain chain, WalletManager wallets, TransactionService transactionService,
                         TransactionVerificationCenter center, BlockChainDisplayService display,
                         WalletDisplayService walletDisplay, P2pService? p2p)
        {
            _chain = chain;
            _wallets = wallets;
            _transactionService = transactionService;
            _center = center;
            _display = display;
            _walletDisplay = walletDisplay;
            _p2p = p2p;
        }

        // ===== Меню =====

        public void PrintMenu()
        {
            Console.WriteLine();
            Line();
            Console.WriteLine($" Активний гаманець: {(Active == null ? "не вибрано" : $"{Active.Name} ({Short(Active.Address)})")}");
            if (Active != null)
            {
                Console.WriteLine($" Баланс: {_chain.GetBalance(Active.Address)} підтверджено | " +
                                  $"{_chain.GetAvailableBalance(Active.Address)} доступно");
            }
            Console.WriteLine($" Блоків: {_chain.Chain.Count} | Mempool: {_chain.PendingTransactions.Count}" +
                              (_p2p == null ? "" : $" | Сусідів: {_p2p.Peers.Count}{(_p2p.IsOnline ? "" : " (ОФЛАЙН)")}"));
            Line();
            Console.WriteLine(" 1. Створити гаманець        6. Mempool");
            Console.WriteLine(" 2. Вибрати активний         7. Список сусідів");
            Console.WriteLine(" 3. Переказ                  8. Стан блокчейну");
            Console.WriteLine(" 4. Баланс                   9. Замайнити блок");
            Console.WriteLine(" 5. Історія транзакцій       0. Вихід");
            Console.WriteLine(" dev — команди для тестів і атак");
            Line();
            Console.Write("> ");
        }

        //true — пункт меню оброблено; false — це не пункт меню (можливо, стара команда)
        public async Task<bool> HandleAsync(string choice)
        {
            switch (choice)
            {
                case "1": CreateWallet(); return true;
                case "2": SelectWallet(); return true;
                case "3": await TransferAsync(); return true;
                case "4": ShowBalance(); return true;
                case "5": ShowHistory(); return true;
                case "6": ShowMempool(); return true;
                case "7": ShowPeers(); return true;
                case "8": ShowChainState(); return true;
                case "9": await MineAsync(); return true;
                default: return false;
            }
        }

        // ===== 1. Створення =====

        private void CreateWallet()
        {
            Console.Write("Ім'я нового гаманця: ");
            var (wallet, error) = _wallets.CreateWallet(Console.ReadLine() ?? "");
            if (wallet == null)
            {
                Error(error);
                return;
            }

            _walletDisplay.PrintWallet(wallet);
            Active = wallet;   //новий гаманець одразу стає активним
            Ok($"Гаманець створено і вибрано активним: {wallet.Name}");
        }

        // ===== 2. Вибір активного =====

        private void SelectWallet()
        {
            var all = _wallets.GetAll();
            if (all.Count == 0)
            {
                Error("Гаманців немає — створіть (пункт 1)");
                return;
            }

            for (int i = 0; i < all.Count; i++)
            {
                var w = all[i];
                var mark = w == Active ? "►" : " ";
                Console.WriteLine($"{mark} {i + 1,2}. {w.Name,-12} {Short(w.Address)}  {_chain.GetBalance(w.Address),10}");
            }

            Console.Write("Номер або ім'я: ");
            var input = (Console.ReadLine() ?? "").Trim();
            var chosen = int.TryParse(input, out var n) && n >= 1 && n <= all.Count
                ? all[n - 1]
                : _wallets.FindByName(input);

            if (chosen == null)
            {
                Error("Гаманець не знайдено");
                return;
            }

            Active = chosen;
            Ok($"Активний гаманець: {chosen.Name}");
        }

        // ===== 3. Переказ =====

        private async Task TransferAsync()
        {
            if (!RequireActive()) return;
            var from = Active!;

            Console.Write("Отримувач (адреса з 40 символів або ім'я свого гаманця): ");
            var input = (Console.ReadLine() ?? "").Trim();
            var toAddress = _wallets.FindByName(input)?.Address ?? input.ToLower();

            if (!WalletService.IsValidAddress(toAddress))
            {
                Error("Неправильний отримувач: потрібна адреса з 40 символів 0-9, a-f або ім'я гаманця");
                return;
            }
            if (toAddress == from.Address)
            {
                Error("Не можна переказати самому собі");
                return;
            }

            var available = _chain.GetAvailableBalance(from.Address);
            Console.Write($"Сума (доступно {available}): ");
            if (!TryReadAmount(out var amount))
            {
                Error("Сума має бути додатним числом");
                return;
            }
            if (amount > available)
            {
                Error($"Недостатньо коштів: доступно {available}");
                return;
            }

            Console.Write($"{from.Name} → {NameOf(toAddress)}: {amount}. Підтвердити? (y/n): ");
            if ((Console.ReadLine() ?? "").Trim().ToLower() != "y")
            {
                Console.WriteLine("Скасовано.");
                return;
            }

            try
            {
                var tx = _transactionService.CreateTransaction(from, toAddress, amount);
                var result = _center.Submit(tx);   //та сама перевірка, що й завжди
                _display.PrintVerificationResult(result);

                if (result.IsValid && _p2p != null)
                {
                    await _p2p.BroadcastTransaction(tx);
                    Ok("Транзакцію поширено в мережу");
                }
            }
            catch (ArgumentException ex)
            {
                Error(ex.Message);
            }
        }

        //Приймаємо і "2.5", і "2,5"
        private static bool TryReadAmount(out decimal amount)
        {
            var text = (Console.ReadLine() ?? "").Trim().Replace(',', '.');
            return decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out amount)
                   && amount > 0;
        }

        // ===== 4. Баланс =====

        private void ShowBalance()
        {
            if (!RequireActive()) return;
            var address = Active!.Address;
            var confirmed = _chain.GetBalance(address);
            var available = _chain.GetAvailableBalance(address);

            Console.WriteLine($"Гаманець:       {Active.Name}");
            Console.WriteLine($"Адреса:         {address}");
            Console.WriteLine($"Підтверджений:  {confirmed}  (за блоками ланцюга)");
            Console.WriteLine($"Зарезервовано:  {confirmed - available}  (вихідні перекази в mempool)");
            Color(ConsoleColor.Green, $"Доступний:      {available}  (можна витратити зараз)");
        }

        // ===== 5. Історія =====

        private void ShowHistory()
        {
            if (!RequireActive()) return;
            var address = Active!.Address;
            var history = _chain.GetHistory(address);

            Console.WriteLine($"Історія {Active.Name}: підтверджених транзакцій {history.Count}");
            Console.WriteLine($"{"Блок",5}  {"Час (UTC)",-19} {"Сума",12}  Контрагент");
            foreach (var (blockIndex, time, tx) in history)
            {
                bool incoming = tx.To == address;
                var other = tx.IsCoinbase ? "нагорода за блок" : NameOf(incoming ? tx.From : tx.To);
                Color(incoming ? ConsoleColor.Green : ConsoleColor.Red,
                    $"{"#" + blockIndex,5}  {time:yyyy-MM-dd HH:mm:ss} {(incoming ? "+" : "-") + tx.Amount,12}  " +
                    $"{(incoming ? "від" : "до")} {other}");
            }

            var pending = _chain.PendingTransactions.Where(t => t.From == address || t.To == address).ToList();
            if (pending.Count > 0)
            {
                Console.WriteLine($"Очікують підтвердження (mempool): {pending.Count}");
                foreach (var tx in pending)
                {
                    bool incoming = tx.To == address;
                    Color(ConsoleColor.DarkYellow,
                        $"{"⏳",5}  {tx.TimeStamp:yyyy-MM-dd HH:mm:ss} {(incoming ? "+" : "-") + tx.Amount,12}  " +
                        $"{(incoming ? "від" : "до")} {NameOf(incoming ? tx.From : tx.To)}");
                }
            }
        }

        // ===== 6–8. Mempool, сусіди, стан =====

        private void ShowMempool()
        {
            foreach (var (tx, reason) in _chain.CleanupMempool())
            {
                Console.WriteLine($"🗑 Видалено {tx.Id[..8]}...: {reason}");
            }
            _display.DisplayMempoolEntries(_chain.MempoolEntries, _chain.MaxTransactionsPerBlock, _chain.MempoolMaxAge);
        }

        private void ShowPeers()
        {
            if (_p2p == null)
            {
                Console.WriteLine("Звичайний режим — мережі немає (запустіть у режимі 2).");
                return;
            }

            Console.WriteLine($"Сусідів: {_p2p.Peers.Count}, вузол {(_p2p.IsOnline ? "онлайн" : "ОФЛАЙН")}");
            foreach (var (ip, port) in _p2p.Peers)
            {
                Console.WriteLine($"  {ip}:{port}");
            }
        }

        private void ShowChainState()
        {
            var last = _chain.Chain[^1];
            var check = _chain.FindFirstError();

            Console.WriteLine($"Блоків:        {_chain.Chain.Count} (останній #{last.Index})");
            Console.WriteLine($"Останній хеш:  {last.Hash}");
            Console.WriteLine($"Складність:    {_chain.Difficulty}");
            Console.WriteLine($"Нагорода:      {_chain.GetCurrentReward()} (наступний халвінг на блоці #{_chain.GetNextHalvingBlock()})");
            Console.WriteLine($"Mempool:       {_chain.PendingTransactions.Count} транзакцій");
            Color(check.IsValid ? ConsoleColor.Green : ConsoleColor.Red,
                  check.IsValid ? "Перевірка:     ✔ ланцюг валідний" : $"Перевірка:     ✘ {check.Message}");
        }

        // ===== 9. Майнінг =====

        private async Task MineAsync()
        {
            if (!RequireActive()) return;

            var result = await _chain.MinePendingAsync(Active!.Address);
            _display.PrintBlockCreationResult(result);

            if (result.Success && result.Block != null)
            {
                if (_p2p != null)
                {
                    await _p2p.BroadcastBlock(result.Block);
                }
                Ok($"{Active.Name} отримав нагороду {result.Block.Transactions[0].Amount}");
            }
        }

        // ===== Допоміжні =====

        private bool RequireActive()
        {
            if (Active != null) return true;
            Error("Спочатку виберіть активний гаманець (пункт 2) або створіть новий (пункт 1)");
            return false;
        }

        //Ім'я, якщо адреса — наш гаманець; інакше скорочена адреса (гаманець іншої ноди)
        private string NameOf(string address)
        {
            var local = _wallets.GetAll().FirstOrDefault(w => w.Address == address);
            return local?.Name ?? Short(address);
        }

        private static string Short(string address)
        {
            return address.Length > 12 ? $"{address[..6]}…{address[^4..]}" : address;
        }

        private static void Line() => Console.WriteLine(new string('─', 52));
        private static void Ok(string text) => Color(ConsoleColor.Green, "✔ " + text);
        private static void Error(string text) => Color(ConsoleColor.Red, "✘ " + text);

        private static void Color(ConsoleColor color, string text)
        {
            var old = Console.ForegroundColor;
            Console.ForegroundColor = color;
            Console.WriteLine(text);
            Console.ForegroundColor = old;
        }
    }
}