using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Diagnostics;


using BlockChain_1.Models;
using BlockChain_1.Service;

namespace BlockChain_1
{
    public class BlockChain
    {
        //Список блоків у ланцюжку
        public List<Block> Chain { get; set; }
        public int Difficulty { get; set; } = 4;
        public int MiningRunsCount { get; private set; }
        private readonly int _adjustmentInterval = 3;
        private readonly bool _autoAdjust;
        private readonly double _targetBlockTime = 1.0;
        private readonly MiningService _miningService;
        //Початкова винагорода за блок
        public const decimal InitialReward = 50m;
        //Кожні скільки блоків винагорода зменшується вдвічі
        public const int HalvingInterval = 5;
        //Пул транзакцій, що очікують на блок (додавати тільки через AddTransaction)
        private readonly Mempool _mempool = new Mempool();
        //Захист ланцюга від одночасної зміни з кількох потоків (меню + мережа)
        private readonly object _chainLock = new object();
        //Спрацьовує після кожної зміни ланцюга — Program зберігає файл
        public event Action? ChainChanged;

        //Максимальна кількість звичайних транзакцій у блоці (без coinbase)
        public int MaxTransactionsPerBlock { get; private set; } = 3;

        //Вміст mempool — тільки для читання
        public IReadOnlyList<Transaction> PendingTransactions => _mempool.PendingTransactions;

        //Сервіс для підрахунку балансів
        private readonly BalanceService _balanceService;
        //Сервіс для обробки транзакцій
        private readonly TransactionService _transactionService;

        //Хешування сервіс для обчислення хешів
        private readonly HashingService _hashingService;

        //Конструктор класу BlockChain
        public BlockChain(int difficulty = 4, bool autoAdjust = true)
        {
            Chain = new List<Block>();
            _hashingService = new HashingService();
            _miningService = new MiningService(_hashingService);
            _transactionService = new TransactionService();
            Difficulty = difficulty;
            //Додаємо генезис-блок до ланцюжка
            AddGenesisBlock();
            _autoAdjust = autoAdjust;
            _balanceService = new BalanceService();
        }

        private void AddGenesisBlock()
        {
            //Створюємо перший блок (генезис-блок) з індексом 0 та порожніми даними
            var genesisBlock = new Block
            {
                Index = 0,
                //Генезис однаковий на всіх вузлах мережі (як у Bitcoin — "зашитий" у код)
                TimeStamp = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                Transactions = new List<Transaction>(),
                PreviousHash = "0",
                DifficultyAtMining = 0
            };
            //Обчислюємо хеш генезис-блоку
            genesisBlock.Hash = _hashingService.ComputeHash(genesisBlock);
            //Корінь Меркла (у генезис-блоку транзакцій немає — буде порожній рядок)
            genesisBlock.MerkleRoot = _hashingService.ComputeMerkleRoot(genesisBlock.Transactions);
            //Додаємо генезис-блок до ланцюжка
            Chain.Add(genesisBlock);
        }

        public BlockCreationResult AddBlock(List<Transaction> transactions, string minerAddress)
        {
            var result = new BlockCreationResult();

            if (string.IsNullOrWhiteSpace(minerAddress))
            {
                result.Errors.Add("Не вказано адресу майнера");
                return result;
            }

            result.Errors.AddRange(ValidateTransactionsForNewBlock(transactions));
            if (!result.Success)
            {
                return result;
            }

            var newBlock = CreateNewBlock(transactions, minerAddress);
            MiningRunsCount++;
            _miningService.MineBlock(newBlock, Difficulty);
            lock (_chainLock)
            {
                //Поки йшов майнінг, інший вузол міг додати свій блок — тоді наш застарів
                if (Chain[Chain.Count - 1].Hash != newBlock.PreviousHash)
                {
                    result.Errors.Add("Поки йшов майнінг, у ланцюг додано блок від іншого вузла — наш блок застарів");
                    return result;
                }
                Chain.Add(newBlock);
            }
            ChainChanged?.Invoke();      // ← сюда


            if (_autoAdjust && newBlock.Index % _adjustmentInterval == 0)
            {
                AdjustDifficulty();
            }

            result.Block = newBlock;
            return result;
        }

        public async Task<BlockCreationResult> AddBlockAsync(List<Transaction> transactions, string minerAddress)
        {
            var result = new BlockCreationResult();

            result.Errors.AddRange(ValidateTransactionsForNewBlock(transactions));
            if (!result.Success)
            {
                return result;
            }

            var newBlock = CreateNewBlock(transactions, minerAddress);
            MiningRunsCount++;
            await _miningService.MineBlockParallelAsync(newBlock, Difficulty, Environment.ProcessorCount);
            lock (_chainLock)
            {
                //Поки йшов майнінг, інший вузол міг додати свій блок — тоді наш застарів
                if (Chain[Chain.Count - 1].Hash != newBlock.PreviousHash)
                {
                    result.Errors.Add("Поки йшов майнінг, у ланцюг додано блок від іншого вузла — наш блок застарів");
                    return result;
                }
                Chain.Add(newBlock);
            }
            ChainChanged?.Invoke();

            if (_autoAdjust && newBlock.Index % _adjustmentInterval == 0)
            {
                AdjustDifficulty();
            }

            result.Block = newBlock;
            return result;
        }

        //Перевіряє ВЕСЬ список транзакцій нового блоку. Повертає всі знайдені проблеми
        public List<string> ValidateTransactionsForNewBlock(List<Transaction> transactions)
        {
            var errors = new List<string>();

            if (transactions == null)
            {
                errors.Add("Список транзакцій відсутній");
                return errors;
            }
            //Порожній список — це нормально: у блоці буде лише нагорода майнеру

            //Id усіх транзакцій, які вже є в ланцюгу -> номер блоку
            var existingIds = new Dictionary<string, int>();
            foreach (var block in Chain)
            {
                foreach (var tx in block.Transactions)
                {
                    existingIds.TryAdd(tx.Id, block.Index);
                }
            }

            //Id, які вже зустрілися в новому блоці
            var seenIds = new HashSet<string>();
            //Скільки кожен відправник уже витратив у цьому новому блоці
            var spentInBlock = new Dictionary<string, decimal>();

            for (int i = 0; i < transactions.Count; i++)
            {
                var tx = transactions[i];

                if (tx == null)
                {
                    errors.Add($"Транзакція #{i + 1}: відсутня (null)");
                    continue;
                }

                var label = $"Транзакція #{i + 1} ({tx.From} -> {tx.To}: {tx.Amount})";

                //Coinbase додає тільки сам ланцюг
                if (tx.IsCoinbase)
                {
                    errors.Add($"{label}: coinbase-транзакцію не можна додавати вручну");
                    continue;
                }

                //1. Правильність даних
                var (isValid, errorMessage) = _transactionService.ValidateTransaction(tx);
                if (!isValid)
                {
                    errors.Add($"{label}: {errorMessage}");
                }

                //2. Id взагалі заданий
                if (string.IsNullOrWhiteSpace(tx.Id))
                {
                    errors.Add($"{label}: порожній Id");
                    continue; //далі перевіряти Id немає сенсу
                }

                //3. Повтор Id всередині нового блоку
                if (!seenIds.Add(tx.Id))
                {
                    errors.Add($"{label}: Id {Short(tx.Id)} повторюється всередині нового блоку");
                }

                //4. Така транзакція вже є в Blockchain
                if (existingIds.TryGetValue(tx.Id, out var blockIndex))
                {
                    errors.Add($"{label}: транзакція з Id {Short(tx.Id)} вже є в блоці #{blockIndex}");
                }

                //Баланс — тільки якщо дані транзакції правильні
                if (isValid)
                {
                    var alreadySpent = spentInBlock.GetValueOrDefault(tx.From);
                    var available = _balanceService.GetBalance(tx.From, Chain) - alreadySpent;

                    if (tx.Amount > available)
                    {
                        errors.Add($"{label}: недостатньо коштів (доступно {available}, потрібно {tx.Amount})");
                    }
                    else
                    {
                        spentInBlock[tx.From] = alreadySpent + tx.Amount;
                    }
                }
            }

            return errors;
        }

        //Перевіряє транзакції і готує новий блок (ще без майнінгу)
        //Готує новий блок (без перевірки і без майнінгу)
        private Block CreateNewBlock(List<Transaction> transactions, string minerAddress)
        {
            var transactionCopy = new List<Transaction>(transactions);

            //Нагорода майнеру — завжди перша транзакція блоку
            var coinbase = Transaction.CreateCoinbaseTransaction(minerAddress, GetCurrentReward());
            transactionCopy.Insert(0, coinbase);
            //Хеші листя рахуємо один раз: з них і корінь, і еталонний список
            var leafHashes = transactionCopy.Select(_hashingService.ComputeLeafHash).ToList();

            var lastBlock = Chain[Chain.Count - 1];
            return new Block
            {
                Index = lastBlock.Index + 1,
                TimeStamp = DateTime.UtcNow,
                Transactions = transactionCopy,
                MerkleRoot = _hashingService.ComputeMerkleRootFromHashes(leafHashes),
                ReferenceTransactionHashes = leafHashes,
                PreviousHash = lastBlock.Hash,
                DifficultyAtMining = Difficulty
            };
        }
        public Block? FindBlockByIndex(int index)
        {
            return Chain.FirstOrDefault(block => block.Index == index);
        }

        //Баланс адреси за поточним ланцюгом
        public decimal GetBalance(string address)
        {
            return _balanceService.GetBalance(address, Chain);
        }

        //Доступний баланс = підтверджений мінус вихідні транзакції, які ще чекають у mempool
        public decimal GetAvailableBalance(string address)
        {
            var reserved = _mempool.PendingTransactions
                .Where(t => t.From == address)
                .Sum(t => t.Amount);
            return GetBalance(address) - reserved;
        }

        //Усі підтверджені транзакції адреси: номер блоку, час блоку, транзакція
        public List<(int blockIndex, DateTime time, Transaction tx)> GetHistory(string address)
        {
            return Chain
                .SelectMany(b => b.Transactions
                    .Where(t => t.From == address || t.To == address)
                    .Select(t => (b.Index, b.TimeStamp, t)))
                .ToList();
        }

        //Винагорода за блок з указаним номером
        public decimal GetRewardForBlock(int blockIndex)
        {
            if (blockIndex <= 0)
            {
                return 0m; //генезис-блок без нагороди
            }

            int halvings = (blockIndex - 1) / HalvingInterval;

            var reward = InitialReward;
            for (int i = 0; i < halvings; i++)
            {
                reward /= 2;
            }

            //Як у Bitcoin: не дрібніше 8 знаків після коми (1 сатоші = 0.00000001)
            return Math.Round(reward, 8, MidpointRounding.ToZero);
        }

        //Поточна винагорода — за наступний блок, який буде замайнено
        public decimal GetCurrentReward()
        {
            var nextIndex = Chain[Chain.Count - 1].Index + 1;
            return GetRewardForBlock(nextIndex);
        }

        //Номер блоку, з якого почнеться наступний халвінг
        public int GetNextHalvingBlock()
        {
            var nextIndex = Chain[Chain.Count - 1].Index + 1;
            int halvings = (nextIndex - 1) / HalvingInterval;
            return (halvings + 1) * HalvingInterval + 1;
        }

        //Чи вистачить коштів з урахуванням черги
        public bool HasSufficientBalance(string address, decimal amount, List<Transaction> pending)
        {
            return _balanceService.HasSufficientBalance(address, amount, Chain, pending);
        }

        //Чи є транзакція з таким Id у будь-якому блоці ланцюга
        public bool IsAlreadyInChain(string txId)
        {
            return Chain.Any(block => block.Transactions.Any(t => t.Id == txId));
        }

        //Чи є транзакція з таким Id у mempool (для P2P: щоб не обробляти повторно)
        public bool IsInMempool(string txId)
        {
            return _mempool.PendingTransactions.Any(t => t.Id == txId);
        }

        //Додати транзакцію в mempool — з перевірками, яких сам mempool зробити не може
        //Подати транзакцію в mempool
        public (bool isSuccess, string message) SubmitTransaction(Transaction tx)
        {
            if (tx == null)
            {
                return (false, "Транзакція відсутня");
            }

            lock (_chainLock)   //транзакції приходять і з меню, і з мережі одночасно
            {
                //Рівень 1: вже підтверджену транзакцію не приймаємо — перевірка першою
                if (IsAlreadyInChain(tx.Id))
                {
                    return _mempool.Reject(tx, "Транзакція з таким Id вже є в Blockchain (повторна відправка)");
                }

                CleanupMempool();

                if (!tx.IsCoinbase &&
                    !HasSufficientBalance(tx.From, tx.Amount, _mempool.PendingTransactions.ToList()))
                {
                    return _mempool.Reject(tx, $"Недостатньо коштів: баланс {GetBalance(tx.From)}, " +
                                               "частина вже може бути зарезервована в mempool");
                }

                return _mempool.AddTransaction(tx);
            }
        }

        //Перевірка черги: видаляє прострочені та вже підтверджені транзакції
        public List<(Transaction transaction, string reason)> CleanupMempool()
        {
            var removed = _mempool.RemoveExpired();
            removed.AddRange(_mempool.RemoveConfirmed(IsAlreadyInChain));
            return removed;
        }

        //Записи mempool з часом надходження
        public IReadOnlyList<MempoolEntry> MempoolEntries => _mempool.Entries;

        //Журнал відхилень і видалень
        public IReadOnlyList<string> MempoolLog => _mempool.Log;

        //Правила mempool (можна змінити для тестів)
        public TimeSpan MempoolMaxAge
        {
            get => _mempool.MaxAge;
            set => _mempool.MaxAge = value;
        }

        public int MaxPendingPerWallet => _mempool.MaxPendingPerWallet;

        //Замайнити блок з транзакцій mempool
        public async Task<BlockCreationResult> MinePendingAsync(string minerAddress)
        {
            CleanupMempool();   //не майнимо прострочені та вже підтверджені
            var batch = _mempool.Peek(MaxTransactionsPerBlock);

            //Усі перевірки, coinbase і майнінг уже є в AddBlockAsync
            var result = await AddBlockAsync(batch, minerAddress);

            if (result.Success)
            {
                _mempool.RemoveTransactions(batch);
            }

            return result;
        }

        public void ClearMempool()
        {
            _mempool.Clear();
        }

        //Блоки, де людина була відправником або отримувачем
        public List<Block> FindBlocksByParticipant(string name)
        {
            return Chain
                .Where(block => block.Transactions.Any(tx =>
                    tx.From.Equals(name, StringComparison.OrdinalIgnoreCase) ||
                    tx.To.Equals(name, StringComparison.OrdinalIgnoreCase)))
                .ToList();
        }
        //Знаходить перший пошкоджений блок і причину. Якщо все добре — IsValid = true
        public BlockValidationResult FindFirstInvalidBlock()
        {
            for (int i = 0; i < Chain.Count; i++)
            {
                var error = CheckBlockStructure(i);
                if (error != null)
                {
                    return error;
                }
            }
            return new BlockValidationResult(); //пошкоджень немає
        }

        //Повна перевірка від генезису: структура кожного блоку + кожна транзакція.
        //Повертає перший блок з помилкою, причину і (якщо можна визначити) Id транзакції
        public BlockValidationResult FindFirstError()
        {
            var seenIds = new HashSet<string>();                  //Id усіх уже перевірених транзакцій
            var balances = new Dictionary<string, decimal>();     //баланси, відтворені блок за блоком

            for (int i = 0; i < Chain.Count; i++)
            {
                var block = Chain[i];

                //1. Структура блоку
                var structural = CheckBlockStructure(i);
                if (structural != null)
                {
                    //Якщо не збігся MerkleRoot — шукаємо, яку саме транзакцію змінено
                    if (structural.Error == ValidationError.InvalidMerkleRoot)
                    {
                        var (corrupted, trusted) = FindCorruptedTransactions(block);
                        if (trusted && corrupted.Count > 0)
                        {
                            structural.TransactionId = corrupted[0].TransactionId;
                            structural.Message += $"; змінено транзакцій: {corrupted.Count}, перша на позиції {corrupted[0].Position}";
                        }
                    }
                    return structural;
                }

                if (i == 0)
                {
                    continue; //генезис-блок без транзакцій
                }

                //2. Coinbase: перша транзакція, правильна нагорода
                if (block.Transactions.Count == 0 || !block.Transactions[0].IsCoinbase)
                {
                    return ChainError(block, ValidationError.InvalidCoinbase, null,
                        "перша транзакція блоку має бути coinbase (нагорода майнеру)");
                }

                var coinbase = block.Transactions[0];
                var expectedReward = GetRewardForBlock(block.Index);
                if (coinbase.From != "Coinbase" || coinbase.Amount != expectedReward)
                {
                    return ChainError(block, ValidationError.InvalidCoinbase, coinbase.Id,
                        $"нагорода {coinbase.Amount}, а за правилами має бути {expectedReward}");
                }

                //3. Кожна транзакція по порядку
                foreach (var tx in block.Transactions)
                {
                    if (!seenIds.Add(tx.Id))
                    {
                        return ChainError(block, ValidationError.DuplicateTransaction, tx.Id,
                            "транзакція з таким Id уже була раніше в ланцюгу");
                    }

                    if (tx.IsCoinbase)
                    {
                        if (tx != coinbase)
                        {
                            return ChainError(block, ValidationError.InvalidCoinbase, tx.Id,
                                "у блоці більше однієї coinbase-транзакції");
                        }
                        balances[tx.To] = balances.GetValueOrDefault(tx.To) + tx.Amount;
                        continue;
                    }

                    var (isValid, reason) = _transactionService.ValidateTransaction(tx);
                    if (!isValid)
                    {
                        return ChainError(block, ValidationError.InvalidTransaction, tx.Id, reason);
                    }

                    var available = balances.GetValueOrDefault(tx.From);
                    if (tx.Amount > available)
                    {
                        return ChainError(block, ValidationError.InsufficientFunds, tx.Id,
                            $"у відправника було {available}, а переказ на {tx.Amount}");
                    }

                    balances[tx.From] = available - tx.Amount;
                    balances[tx.To] = balances.GetValueOrDefault(tx.To) + tx.Amount;
                }
            }

            return new BlockValidationResult { Message = "Ланцюжок пройшов перевірку" };
        }

        //Перевірка блоку, що прийшов від іншого вузла. null — усе гаразд, інакше причина
        public string? ValidateIncomingBlock(Block block)
        {
            var last = Chain[Chain.Count - 1];

            if (block.Index != last.Index + 1)
                return $"очікувався блок #{last.Index + 1}, а прийшов #{block.Index}";

            if (block.PreviousHash != last.Hash)
                return "PreviousHash не збігається з останнім блоком (інша гілка або інший генезис)";

            if (block.DifficultyAtMining < Difficulty)
                return $"складність {block.DifficultyAtMining} менша за потрібну {Difficulty}";

            if (block.MerkleRoot != _hashingService.ComputeMerkleRoot(block.Transactions))
                return "MerkleRoot не відповідає транзакціям";

            if (block.Hash != _hashingService.ComputeHash(block))
                return "Hash не відповідає даним блоку";

            if (!block.Hash.StartsWith(new string('0', block.DifficultyAtMining)))
                return "Proof of Work не виконано";

            if (block.Transactions.Count == 0 || !block.Transactions[0].IsCoinbase)
                return "перша транзакція має бути coinbase";

            var coinbase = block.Transactions[0];
            var reward = GetRewardForBlock(block.Index);
            if (coinbase.From != "Coinbase" || coinbase.Amount != reward)
                return $"неправильна нагорода: {coinbase.Amount}, за правилами {reward}";

            //Звичайні транзакції — тими самими правилами, що й локальні (підпис, повтори, баланс)
            var errors = ValidateTransactionsForNewBlock(block.Transactions.Skip(1).ToList());
            if (errors.Count > 0)
                return string.Join("; ", errors);

            return null;
        }

        //Додати блок від іншого вузла (на дошці — TryAddBlock)
        public (bool success, string message) TryAddBlock(Block block)
        {
            lock (_chainLock)
            {
                var error = ValidateIncomingBlock(block);
                if (error != null)
                {
                    return (false, error);
                }

                Chain.Add(block);
                _mempool.RemoveTransactions(block.Transactions);   //ці транзакції вже підтверджені

                if (_autoAdjust && block.Index % _adjustmentInterval == 0)
                {
                    AdjustDifficulty();
                }

                ChainChanged?.Invoke();

                return (true, $"Блок #{block.Index} додано");
            }
        }

        //Правило найдовшого ланцюга: замінити свій ланцюг на довший валідний від іншого вузла
        public (bool replaced, string message, List<(Transaction transaction, string reason)> removed)
            ReplaceChain(List<Block> newChain)
        {
            var removed = new List<(Transaction transaction, string reason)>();

            lock (_chainLock)
            {
                if (newChain == null || newChain.Count == 0)
                    return (false, "отримано порожній ланцюг", removed);

                if (newChain.Count <= Chain.Count)
                    return (false, $"ланцюг не довший за наш ({newChain.Count} блоків, у нас {Chain.Count})", removed);

                if (newChain[0].Hash != Chain[0].Hash)
                    return (false, "інший генезис-блок — це інша мережа", removed);

                if (newChain.Skip(1).Any(b => b.DifficultyAtMining < Difficulty))
                    return (false, $"у ланцюгу є блоки зі складністю меншою за {Difficulty}", removed);

                //Пробуємо: тимчасово ставимо новий ланцюг і проганяємо ПОВНУ перевірку
                var oldChain = Chain;
                Chain = newChain;
                var check = FindFirstError();
                if (!check.IsValid)
                {
                    Chain = oldChain;   //відкат — свій ланцюг не втрачаємо
                    return (false, $"ланцюг недійсний: {check.Message}", removed);
                }

                //1. Старий mempool перевіряємо відносно НОВОГО ланцюга
                removed.AddRange(RevalidateMempool());

                //2. Транзакції з наших відкинутих блоків, яких немає в новому ланцюгу, — назад у mempool
                var orphaned = oldChain.Skip(1)
                    .SelectMany(b => b.Transactions)
                    .Where(t => !t.IsCoinbase && !IsAlreadyInChain(t.Id))
                    .ToList();

                int restored = 0;
                foreach (var tx in orphaned)
                {
                    var (ok, reason) = SubmitTransaction(tx);
                    if (ok) restored++;
                    else removed.Add((tx, $"з відкинутого блоку, не повернута: {reason}"));
                }
                ChainChanged?.Invoke();
                return (true, $"ланцюг замінено: тепер {Chain.Count} блоків (було {oldChain.Count}), " +
                              $"повернуто з відкинутих блоків: {restored}", removed);
            }
        }

        //Перевірка черги після заміни ланцюга: підтверджені та конфліктні — видаляємо
        private List<(Transaction transaction, string reason)> RevalidateMempool()
        {
            return _mempool.Revalidate((tx, kept) =>
            {
                if (IsAlreadyInChain(tx.Id))
                    return "вже підтверджена в новому ланцюгу";

                if (!HasSufficientBalance(tx.From, tx.Amount, kept))
                    return $"конфлікт з новим ланцюгом: недостатньо коштів (баланс {GetBalance(tx.From)})";

                return null;   //валідна — залишається
            });
        }

        private static BlockValidationResult ChainError(Block block, ValidationError error, string? txId, string reason)
        {
            return new BlockValidationResult
            {
                BlockIndex = block.Index,
                Error = error,
                TransactionId = txId,
                Message = $"Блок #{block.Index}: {reason}"
            };
        }

        //Рівень 2: порівнює поточні хеші транзакцій з еталонними
        public (List<CorruptedTransaction> corrupted, bool referenceTrusted) FindCorruptedTransactions(Block block)
        {
            var reference = block.ReferenceTransactionHashes;

            //Сам еталон має давати MerkleRoot із заголовка — інакше йому не можна довіряти
            bool referenceTrusted = _hashingService.ComputeMerkleRootFromHashes(reference) == block.MerkleRoot;

            var corrupted = new List<CorruptedTransaction>();
            int count = Math.Max(reference.Count, block.Transactions.Count);

            for (int i = 0; i < count; i++)
            {
                string? original = i < reference.Count ? reference[i] : null;
                var tx = i < block.Transactions.Count ? block.Transactions[i] : null;
                string? current = tx != null ? _hashingService.ComputeLeafHash(tx) : null;

                if (original != current)
                {
                    corrupted.Add(new CorruptedTransaction
                    {
                        TransactionId = tx?.Id ?? "—",
                        Position = i,
                        OriginalHash = original ?? "— (транзакції не було)",
                        CurrentHash = current ?? "— (транзакцію видалено)"
                    });
                }
            }

            return (corrupted, referenceTrusted);
        }

        //Перемайнює блок startIndex і всі наступні, відновлюючи PreviousHash
        public RepairResult RepairChain(int startIndex)
        {
            if (startIndex < 1 || startIndex >= Chain.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(startIndex),
                    $"startIndex має бути від 1 до {Chain.Count - 1}");
            }

            var result = new RepairResult();
            var stopwatch = Stopwatch.StartNew();

            for (int i = startIndex; i < Chain.Count; i++)
            {
                var block = Chain[i];

                //Відновлюємо зв'язок: посилання на (вже новий) Hash попереднього
                block.PreviousHash = Chain[i - 1].Hash;
                block.Nonce = 0;

                //Транзакції могли змінитися — перераховуємо корінь перед майнінгом
                block.MerkleRoot = _hashingService.ComputeMerkleRoot(block.Transactions);

                block.ReferenceTransactionHashes = block.Transactions.Select(_hashingService.ComputeLeafHash).ToList();
                //Майнимо з ПОЧАТКОВОЮ складністю цього блоку
                _miningService.MineBlockParallel(block, block.DifficultyAtMining, Environment.ProcessorCount);

                result.BlocksRemined++;
                result.TotalAttempts += block.Attempts;
            }

            stopwatch.Stop();
            result.DurationSeconds = stopwatch.Elapsed.TotalSeconds;
            result.IsValidAfter = IsChainValid();
            ChainChanged?.Invoke();
            return result;
        }

        //Валідність = немає жодного пошкодженого блоку
        public bool IsChainValid()
        {
            return FindFirstInvalidBlock().IsValid;
        }

        //Скорочений хеш для повідомлень
        private static string Short(string hash)
        {
            return hash.Length > 12 ? hash.Substring(0, 12) + "..." : hash;
        }

        //Копія ланцюга під замком — безпечно серіалізувати, поки мережа додає блоки
        public List<Block> GetChainSnapshot()
        {
            lock (_chainLock)
            {
                return Chain.ToList();
            }
        }

        //Відновлення з файлу: файлу НЕ довіряємо — повна перевірка, як для ланцюга з мережі
        public (bool success, string message) RestoreChain(List<Block> saved)
        {
            lock (_chainLock)
            {
                if (saved == null || saved.Count == 0)
                    return (false, "файл порожній");

                if (saved[0].Hash != Chain[0].Hash)
                    return (false, "інший генезис-блок");

                if (!_autoAdjust && saved.Skip(1).Any(b => b.DifficultyAtMining < Difficulty))
                    return (false, $"у файлі є блоки зі складністю меншою за {Difficulty}");

                var oldChain = Chain;
                Chain = saved;
                var check = FindFirstError();
                if (!check.IsValid)
                {
                    Chain = oldChain;   //відкат: лишаємо тільки генезис
                    return (false, check.Message);
                }

                //Звичайний режим: складність продовжуємо з тієї, з якою майнили останній блок
                if (_autoAdjust && saved.Count > 1)
                {
                    Difficulty = saved[^1].DifficultyAtMining;
                }

                return (true, $"відновлено {Chain.Count} блоків");
            }
        }

        private void AdjustDifficulty()
        {
            var recent = Chain.Where(b => b.Index > 0).TakeLast(_adjustmentInterval).ToList();
            if (recent.Count == 0) return;

            var avgTime = recent.Average(b => b.MiningDuration);

            if (avgTime < _targetBlockTime)
            {
                Difficulty++;
                Console.WriteLine($"Difficulty increased to {Difficulty}");
            }
            else if (avgTime > _targetBlockTime)
            {
                Difficulty = Math.Max(1, Difficulty - 1);
                Console.WriteLine($"Difficulty decreased to {Difficulty}");
            }
        }

        //Формує доказ включення транзакції (null — якщо її немає в жодному блоці)
        public MerkleProof? GetMerkleProof(string transactionId)
        {
            foreach (var block in Chain)
            {
                int index = block.Transactions.FindIndex(t => t.Id == transactionId);
                if (index < 0)
                {
                    continue;
                }

                var levels = _hashingService.GetMerkleLevels(block.Transactions);
                var proof = new MerkleProof
                {
                    TransactionId = transactionId,
                    BlockIndex = block.Index,
                    MerkleRoot = block.MerkleRoot,
                    TotalTransactions = block.Transactions.Count
                };

                //Від листя до рівня під коренем
                for (int level = 0; level < levels.Count - 1; level++)
                {
                    var hashes = levels[level];
                    bool isRightNode = index % 2 == 1;
                    int siblingIndex = isRightNode ? index - 1 : index + 1;

                    if (siblingIndex < hashes.Count)
                    {
                        proof.Steps.Add(new MerkleProofStep
                        {
                            Hash = hashes[siblingIndex],
                            Position = isRightNode ? SiblingPosition.Left : SiblingPosition.Right
                        });
                    }
                    //інакше вузол без пари переноситься вгору без змін — кроку немає

                    index /= 2;   //позиція батьківського вузла
                }

                return proof;
            }

            return null;
        }

      

        //Рівень 1: чи змінювалися транзакції блоку після його створення
        public (bool isValid, string storedRoot, string currentRoot) CheckMerkleIntegrity(Block block)
        {
            var current = _hashingService.ComputeMerkleRoot(block.Transactions);
            return (current == block.MerkleRoot, block.MerkleRoot, current);
        }

        //Структурна перевірка одного блоку. null — якщо все гаразд
        private BlockValidationResult? CheckBlockStructure(int i)
        {


            var block = Chain[i];

            //0. Чи відповідає Merkle Root транзакціям блоку
            var computedRoot = _hashingService.ComputeMerkleRoot(block.Transactions);
            if (block.MerkleRoot != computedRoot)
            {
                return new BlockValidationResult
                {
                    BlockIndex = block.Index,
                    Error = ValidationError.InvalidMerkleRoot,
                    Message = $"Блок #{block.Index}: Merkle Root {Short(block.MerkleRoot)} " +
                              $"не відповідає транзакціям ({Short(computedRoot)}) — транзакції змінено"
                };
            }

            //1. Чи відповідає збережений Hash даним блоку
            var recalculated = _hashingService.ComputeHash(block);
            if (block.Hash != recalculated)
            {
                return new BlockValidationResult
                {
                    BlockIndex = block.Index,
                    Error = ValidationError.InvalidHash,
                    Message = $"Блок #{block.Index}: збережений Hash {Short(block.Hash)} " +
                              $"не відповідає обчисленому {Short(recalculated)} — дані змінено"
                };
            }

            //2. Чи не порушено зв'язок з попереднім блоком
            if (i > 0 && block.PreviousHash != Chain[i - 1].Hash)
            {
                return new BlockValidationResult
                {
                    BlockIndex = block.Index,
                    Error = ValidationError.BrokenPreviousHash,
                    Message = $"Блок #{block.Index}: PreviousHash {Short(block.PreviousHash)} " +
                              $"не дорівнює Hash блоку #{Chain[i - 1].Index} ({Short(Chain[i - 1].Hash)})"
                };
            }

            //3. Proof of Work — за складністю, з якою блок майнили
            var target = new string('0', block.DifficultyAtMining);
            if (!block.Hash.StartsWith(target))
            {
                return new BlockValidationResult
                {
                    BlockIndex = block.Index,
                    Error = ValidationError.InvalidProofOfWork,
                    Message = $"Блок #{block.Index}: Hash {Short(block.Hash)} не починається " +
                              $"з {block.DifficultyAtMining} нулів — Proof of Work не виконано"
                };
            }

            return null; //структура блоку в порядку
        }
    }
}
