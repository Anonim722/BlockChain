using BlockChain_1.Service;
using BlockChain_1;
using BlockChain_1.Models;

Console.OutputEncoding = System.Text.Encoding.UTF8;

Console.WriteLine("Режим: 1 — звичайний, 2 — P2P-вузол");
var p2pMode = (Console.ReadLine() ?? "").Trim() == "2";
P2pService? p2p = null;

//У P2P-режимі — без автокорекції: складність однакова на всіх вузлах, і майнінг швидкий
var blockChain = p2pMode ? new BlockChain(3, autoAdjust: false) : new BlockChain(4);
var displayService = new BlockChainDisplayService();
var transactionService = new TransactionService();

var walletService = new WalletService();
var walletManager = new WalletManager();
var walletDisplay = new WalletDisplayService();
var center = new TransactionVerificationCenter(blockChain);

foreach (var name in new[] { "Alice", "Bob", "Charlie", "Dave", "Eve" })
{
    walletManager.CreateWallet(name);
}

//Гаманець за ім'ям або зрозуміла помилка
Wallet GetWallet(string name)
{
    return walletManager.FindByName(name)
        ?? throw new ArgumentException($"Гаманець \"{name}\" не знайдено");
}

//Підписана транзакція "з імені в ім'я"
Transaction Tx(string from, string to, decimal amount)
{
    return transactionService.CreateTransaction(GetWallet(from), GetWallet(to).Address, amount);
}

var hashingService = new HashingService();   //"зловмиснику" алгоритм хешування відомий

if (p2pMode)
{
    Console.Write("Порт цього вузла (наприклад 5001): ");
    var port = int.TryParse(Console.ReadLine(), out var p) ? p : 5001;
    p2p = new P2pService(blockChain, port);
    _ = p2p.ListenAsync();   //слухаємо у фоні, меню працює паралельно

    Console.Write("IP іншого вузла (Enter — 127.0.0.1): ");
    var otherIp = (Console.ReadLine() ?? "").Trim();
    if (otherIp == "") otherIp = "127.0.0.1";

    Console.Write("Порт одного з учасників мережі (Enter — я перший вузол): ");
    if (int.TryParse(Console.ReadLine(), out var otherPort))
    {
        p2p.AddPeer(otherIp, otherPort);
        await p2p.DiscoverPeers();     //інші адреси — автоматично
        await p2p.SyncWithNetwork();   //потім ланцюг і mempool
    }
}

if (!p2pMode)
{
    //Кожен гаманець майнить по блоку і отримує нагороду — це його стартові кошти
    Console.WriteLine("Початкові кошти: кожен гаманець майнить блок...");
    foreach (var w in walletManager.GetAll())
    {
        blockChain.AddBlock(new List<Transaction>(), w.Address);
    }

    blockChain.AddBlock(new List<Transaction>
    {
        Tx("Alice", "Bob", 10),
        Tx("Bob", "Charlie", 5),
        Tx("Charlie", "Dave", 2)
    }, GetWallet("Alice").Address);
    blockChain.AddBlock(new List<Transaction>
    {
        Tx("Dave", "Alice", 7),
        Tx("Eve", "Bob", 15),
        Tx("Alice", "Eve", 3.5m)
    }, GetWallet("Bob").Address);
    blockChain.AddBlock(new List<Transaction>
    {
        Tx("Bob", "Alice", 4),
        Tx("Charlie", "Eve", 12),
        Tx("Eve", "Dave", 1.25m) 
    }, GetWallet("Charlie").Address);
    blockChain.AddBlock(new List<Transaction>
    {
        Tx("Alice", "Charlie", 20),
        Tx("Dave", "Bob", 6),
        Tx("Bob", "Eve", 9)
    }, GetWallet("Dave").Address);
}

var app = new WalletApp(blockChain, walletManager, transactionService, center,
                        displayService, walletDisplay, p2p);

while (true)
{
    Console.WriteLine();
    while (true)
    {
        app.PrintMenu();
        var enter = (Console.ReadLine() ?? "").Trim();

        if (enter == "0" || enter == "exit")
        {
            break;
        }

        //Пункти 1–9 — користувацьке меню
        if (await app.HandleAsync(enter))
        {
            continue;
        }

        if (enter == "dev")
        {
            Console.WriteLine("addTr | add | display | validate | history | find | check | tamper | hide | remine | repair | experiment | rejectTest | signTest | clearTr | newWallet | wallets | findWallet | balance | balances | coinbaseTest | mempool | mempoolTest | vcSeed | verify | vcList | vcReport | forgeryTest | reward | halvingTest | merkle | merkleTest | audit | mempoolLog | mempoolRulesTest | proof | proofTest | integrity | integrityTest | fullCheck | fullCheckTest | peers | addPeer | sendTo | balanceOf | myIp | rebroadcast | rebroadcastFrom | sync | offline | online | sendFake | sendFakeTx | getMempool | discover");
            continue;
        }

        if (enter == "addTr")
        {
            Console.Write("Від (ім'я): ");
            var fromName = Console.ReadLine() ?? "";
            Console.Write("Кому (ім'я): ");
            var toName = Console.ReadLine() ?? "";

            var fromWallet = walletManager.FindByName(fromName);
            var toWallet = walletManager.FindByName(toName);

            if (fromWallet == null || toWallet == null)
            {
                Console.WriteLine($"Гаманець не знайдено. Доступні: {string.Join(", ", walletManager.GetAll().Select(x => x.Name))}");
                continue;
            }

            Console.Write("Сума: ");
            if (!decimal.TryParse(Console.ReadLine(), out var amount))
            {
                Console.WriteLine("Сума має бути числом.");
                continue;
            }


            try
            {
                var tx = transactionService.CreateTransaction(fromWallet, toWallet.Address, amount);
                var verification = center.Submit(tx);
                displayService.PrintVerificationResult(verification);

                //Прийнята локально — поширюємо в мережу
                if (verification.IsValid && p2p != null)
                {
                    await p2p.BroadcastTransaction(tx);
                }
            }

            catch (ArgumentException ex)
            {
                Console.WriteLine($"Помилка: {ex.Message}");
            }
        }
        else if (enter == "add")
        {
            Console.Write("Хто майнить (ім'я): ");
            var miner = walletManager.FindByName(Console.ReadLine() ?? "");
            if (miner == null)
            {
                Console.WriteLine("Гаманець майнера не знайдено.");
                continue;
            }

            var result = await blockChain.MinePendingAsync(miner.Address);
            displayService.PrintBlockCreationResult(result);

            if (result.Success)
            {
                if (p2p != null && result.Block != null)
                {
                    await p2p.BroadcastBlock(result.Block);
                }
                Console.WriteLine($"{miner.Name} отримав нагороду {result.Block!.Transactions[0].Amount}. " +
                      $"У mempool лишилось: {blockChain.PendingTransactions.Count}");
            }
        }
        else if (enter == "display")
        {
            displayService.DisplayChain(blockChain);
        }
        else if (enter == "validate")
        {
            Console.WriteLine("Is Valid: " + blockChain.IsChainValid());
        }
        else if (enter == "history")
        {
            displayService.PrintDifficultyHistory(blockChain);
        }
        else if (enter == "find")
        {
            Console.Write("Ім'я учасника: ");
            var name = Console.ReadLine() ?? "";
            var address = walletManager.FindByName(name)?.Address ?? name;
            var found = blockChain.FindBlocksByParticipant(address);
            Console.WriteLine($"Знайдено блоків: {found.Count}");
            foreach (var block in found)
            {
                displayService.DisplayBlock(block);
            }
        }
        else if (enter == "check")
        {
            displayService.PrintValidationResult(blockChain.FindFirstInvalidBlock());
        }
        else if (enter == "tamper")
        {
            //Атака, етап 1: змінюємо суму першої транзакції блоку
            var block = AskBlock(blockChain);
            if (block == null || block.Transactions.Count == 0) continue;

            Console.Write("Нова сума: ");
            if (!decimal.TryParse(Console.ReadLine(), out var newAmount)) continue;

            var tx = block.Transactions[0];
            Console.WriteLine($"Було: {tx.From} -> {tx.To}: {tx.Amount}");
            tx.Amount = newAmount;
            Console.WriteLine($"Стало: {tx.From} -> {tx.To}: {tx.Amount}");
        }
        else if (enter == "hide")
        {
            //Атака, етап 2: просто перераховуємо Hash, без майнінгу
            var block = AskBlock(blockChain);
            if (block == null) continue;

            block.MerkleRoot = hashingService.ComputeMerkleRoot(block.Transactions);
            block.Hash = hashingService.ComputeHash(block);
            Console.WriteLine($"Новий Merkle Root: {block.MerkleRoot}");
            Console.WriteLine($"Новий Hash блоку #{block.Index}: {block.Hash}");
        }
        else if (enter == "remine")
        {
            //Атака, етап 3: чесно перемайнюємо ТІЛЬКИ один блок
            var block = AskBlock(blockChain);
            if (block == null) continue;

            block.Nonce = 0;
            new MiningService(hashingService)
                .MineBlockParallel(block, block.DifficultyAtMining, Environment.ProcessorCount);
        }
        else if (enter == "repair")
        {
            var check = blockChain.FindFirstInvalidBlock();
            if (check.IsValid)
            {
                Console.WriteLine("Ланцюг і так валідний.");
                continue;
            }

            Console.WriteLine($"Відновлюємо з блоку #{check.BlockIndex}...");
            var repair = blockChain.RepairChain(check.BlockIndex);
            displayService.PrintRepairResult(repair);
        }
        else if (enter == "experiment")
        {
            //Як складність впливає на вартість підробки
            var results = new List<(int difficulty, RepairResult result)>();

            foreach (var d in new[] { 3, 4, 5 })
            {
                Console.WriteLine($"\n--- Складність {d} ---");
                var testChain = new BlockChain(d, autoAdjust: false);
                for (int b = 1; b <= 4; b++)
                {
                    await testChain.AddBlockAsync(new List<Transaction>
            {
                Tx("Alice", "Bob", b)
            }, GetWallet("Dave").Address);
                }

                testChain.Chain[1].Transactions[0].Amount = 1000; //підробка в блоці 1
                results.Add((d, testChain.RepairChain(1)));
            }

            Console.WriteLine();
            Console.WriteLine($"{"Difficulty",-10} | {"Блоків",-6} | {"Спроб",-12} | {"Час (с)",-8} | IsValid");
            Console.WriteLine(new string('-', 60));
            foreach (var (d, r) in results)
            {
                Console.WriteLine($"{d,-10} | {r.BlocksRemined,-6} | {r.TotalAttempts,-12} | {r.DurationSeconds,-8:F3} | {r.IsValidAfter}");
            }
        }
        else if (enter == "clearTr")
        {
            blockChain.ClearMempool();
            Console.WriteLine("Mempool очищено.");
        }
        else if (enter == "rejectTest")
        {
            var existingTx = blockChain.Chain[1].Transactions[0];                 //вже є в ланцюгу
            var repeatedTx = Tx("Alice", "Bob", 1);

            var scenarios = new List<(string name, List<Transaction> txs)>
    {
        ("5 транзакцій, одна з від'ємною сумою", new List<Transaction>
        {
            Tx("Alice", "Bob", 1),
            Tx("Bob", "Charlie", 2),
            new Transaction("Eve", "Dave", -5),        //в обхід сервісу — неправильні дані
            Tx("Dave", "Alice", 3),
            Tx("Charlie", "Eve", 4)
        }),
        ("Повтор Id всередині блоку", new List<Transaction>
        {
            repeatedTx,
            Tx("Bob", "Eve", 2),
            repeatedTx                                  //той самий об'єкт двічі
        }),
        ("Транзакція вже є в Blockchain", new List<Transaction>
        {
            Tx("Eve", "Alice", 5),
            existingTx
        })
    };

            foreach (var (name, txs) in scenarios)
            {
                int blocksBefore = blockChain.Chain.Count;
                int miningBefore = blockChain.MiningRunsCount;

                Console.WriteLine($"\n=== {name} ({txs.Count} транзакцій) ===");
                var result = blockChain.AddBlock(txs, GetWallet("Alice").Address);
                displayService.PrintBlockCreationResult(result);

                bool blocksSame = blockChain.Chain.Count == blocksBefore;
                bool miningSame = blockChain.MiningRunsCount == miningBefore;

                Console.WriteLine($"Блоків: {blocksBefore} -> {blockChain.Chain.Count} " +
                                  (blocksSame ? "✔ не змінилось" : "✘ змінилось!"));
                Console.WriteLine($"Запусків майнінгу: {miningBefore} -> {blockChain.MiningRunsCount} " +
                                  (miningSame ? "✔ майнінг не запускався" : "✘ майнінг запускався!"));
            }

            Console.WriteLine($"\nIs Valid: {blockChain.IsChainValid()}");
        }
        else if (enter == "signTest")
        {
            //1. Суму змінили ПІСЛЯ підпису
            var changed = Tx("Alice", "Bob", 5);
            changed.Amount = 500;

            //2. Eve підписує СВОЇМ ключем, але вказує адресу Alice
            var stolen = new Transaction(GetWallet("Alice").Address, GetWallet("Eve").Address, 50);
            stolen.SenderPublicKey = GetWallet("Eve").PublicKey;
            stolen.Signature = GetWallet("Eve").Sign(stolen.GetDataToSign());

            //3. Копія чужої транзакції з НОВИМ Id (спроба обійти перевірку повтору)
            var original = blockChain.Chain[1].Transactions[0];
            var replay = new Transaction(original.From, original.To, original.Amount); //Id новий
            replay.TimeStamp = original.TimeStamp;
            replay.SenderPublicKey = original.SenderPublicKey;
            replay.Signature = original.Signature;                                     //чужий підпис

            //4. Зовсім без підпису
            var unsigned = new Transaction(GetWallet("Bob").Address, GetWallet("Alice").Address, 1);

            var cases = new (string name, Transaction tx)[]
            {
        ("Сума змінена після підпису", changed),
        ("Eve підписала від імені Alice", stolen),
        ("Копія транзакції з новим Id", replay),
        ("Без підпису", unsigned)
            };

            foreach (var (name, tx) in cases)
            {
                Console.WriteLine($"\n=== {name} ===");
                displayService.PrintBlockCreationResult(blockChain.AddBlock(new List<Transaction> { tx }, GetWallet("Alice").Address));
            }

            Console.WriteLine("\n=== Чесна транзакція Alice -> Bob ===");
            displayService.PrintBlockCreationResult(blockChain.AddBlock(new List<Transaction> { Tx("Alice", "Bob", 1) }, GetWallet("Dave").Address));
        }
        else if (enter == "newWallet")
        {
            Console.Write("Ім'я нового гаманця: ");
            var (wallet, error) = walletManager.CreateWallet(Console.ReadLine() ?? "");

            if (wallet == null)
            {
                Console.WriteLine($"✘ {error}");
            }
            else
            {
                Console.WriteLine("✔ Гаманець створено:");
                walletDisplay.PrintWallet(wallet);
            }
        }
        else if (enter == "wallets")
        {
            walletDisplay.PrintWallets(walletManager.GetAll());
        }
        else if (enter == "findWallet")
        {
            Console.Write("Ім'я або адреса (від 4 символів): ");
            var query = (Console.ReadLine() ?? "").Trim();

            var byName = walletManager.FindByName(query);
            if (byName != null)
            {
                walletDisplay.PrintWallet(byName);
                continue;
            }

            var byAddress = walletManager.FindByAddress(query);
            if (byAddress.Count == 0)
            {
                Console.WriteLine($"Гаманець \"{query}\" не знайдено.");
            }
            else
            {
                walletDisplay.PrintWallets(byAddress);
            }
        }
        else if (enter == "balance")
        {
            Console.Write("Ім'я: ");
            var w = walletManager.FindByName(Console.ReadLine() ?? "");
            if (w == null)
            {
                Console.WriteLine("Гаманець не знайдено.");
                continue;
            }
            Console.WriteLine($"Баланс {w.Name}: {blockChain.GetBalance(w.Address)}");
        }
        else if (enter == "balances")
        {
            decimal total = 0;
            foreach (var w in walletManager.GetAll())
            {
                var b = blockChain.GetBalance(w.Address);
                total += b;
                Console.WriteLine($"{w.Name,-10} {b,10}");
            }
            Console.WriteLine($"{"Разом",-10} {total,10}");
        }
        else if (enter == "coinbaseTest")
        {
            var fake = new Transaction("Coinbase", GetWallet("Eve").Address, 1_000_000) { IsCoinbase = true };
            var r = blockChain.AddBlock(new List<Transaction> { fake }, GetWallet("Eve").Address);
            displayService.PrintBlockCreationResult(r);
            Console.WriteLine($"Баланс Eve: {blockChain.GetBalance(GetWallet("Eve").Address)}");
        }
        else if (enter == "mempool")
        {
            var removed = blockChain.CleanupMempool();
            foreach (var (tx, reason) in removed)
            {
                Console.WriteLine($"🗑 Видалено {tx.Id.Substring(0, 8)}...: {reason}");
            }
            displayService.DisplayMempoolEntries(blockChain.MempoolEntries,
                blockChain.MaxTransactionsPerBlock, blockChain.MempoolMaxAge);
        }
        else if (enter == "mempoolTest")
        {
            //1. П'ять транзакцій — у блок піде тільки 3
            foreach (var (from, to, sum) in new[] { ("Alice", "Bob", 1m), ("Bob", "Charlie", 2m),
             ("Charlie", "Dave", 3m), ("Dave", "Eve", 4m), ("Eve", "Alice", 5m) })
            {
                var (ok, msg) = blockChain.SubmitTransaction(Tx(from, to, sum));
                Console.WriteLine($"{from} -> {to}: {sum}  {(ok ? "✔" : "✘")} {msg}");
            }
            displayService.DisplayMempool(blockChain.PendingTransactions, blockChain.MaxTransactionsPerBlock);

            var mineResult = await blockChain.MinePendingAsync(GetWallet("Alice").Address);
            displayService.PrintBlockCreationResult(mineResult);
            Console.WriteLine($"Після майнінгу у mempool: {blockChain.PendingTransactions.Count}");

            //2. Подвійна витрата через mempool
            var bob = GetWallet("Bob");
            var half = Math.Floor(blockChain.GetBalance(bob.Address) / 2) + 1;   //трохи більше половини
            Console.WriteLine($"\nБаланс Bob: {blockChain.GetBalance(bob.Address)}, два перекази по {half}:");
            Console.WriteLine(blockChain.SubmitTransaction(Tx("Bob", "Eve", half)).message);
            Console.WriteLine(blockChain.SubmitTransaction(Tx("Bob", "Dave", half)).message);

            //3. Повторне додавання вже замайненої транзакції
            var mined = blockChain.Chain.SelectMany(b => b.Transactions).First(t => !t.IsCoinbase);
            Console.WriteLine($"\nПовтор замайненої: {blockChain.SubmitTransaction(mined).message}");
        }
        else if (enter == "vcSeed")
        {
            //Рівень 2: щонайменше 5 чесних транзакцій між різними користувачами
            Console.WriteLine("--- Чесні транзакції ---");
            var honest = new[]
            {
        ("Alice", "Bob", 3m), ("Bob", "Charlie", 2m), ("Charlie", "Dave", 4m),
        ("Dave", "Eve", 1m), ("Eve", "Alice", 2.5m), ("Alice", "Dave", 1.5m)
    };
            foreach (var (from, to, sum) in honest)
            {
                var r = center.Submit(Tx(from, to, sum));
                Console.WriteLine($"{from} -> {to}: {sum}   {(r.IsValid ? "✔" : "✘")} {r.Reason}");
            }

            //Підробки: зміна суми, зміна отримувача, відсутній підпис
            Console.WriteLine("\n--- Підроблені ---");
            var changedAmount = Tx("Alice", "Bob", 5);
            changedAmount.Amount = 500;                                  //змінили суму після підпису

            var changedTo = Tx("Bob", "Charlie", 2);
            changedTo.To = GetWallet("Eve").Address;                     //змінили отримувача після підпису

            var noSignature = Tx("Charlie", "Dave", 1);
            noSignature.Signature = null;                                //прибрали підпис

            var fakes = new[]
            {
        ("Змінена сума", changedAmount),
        ("Змінений отримувач", changedTo),
        ("Без підпису", noSignature)
    };
            foreach (var (name, tx) in fakes)
            {
                var r = center.Submit(tx);
                Console.WriteLine($"{name,-20} {(r.IsValid ? "✔" : "✘")} {r.Reason}");
            }

            //Чи не потрапила жодна підробка в mempool або Blockchain
            var leaked = fakes.Count(f =>
                blockChain.IsAlreadyInChain(f.Item2.Id) ||
                blockChain.PendingTransactions.Any(p => p.Id == f.Item2.Id));
            Console.WriteLine(leaked == 0
                ? "\n✔ Жодна некоректна транзакція не потрапила в mempool чи Blockchain"
                : $"\n✘ Потрапило некоректних: {leaked}");

            Console.WriteLine();
            displayService.PrintVerificationReport(center);
        }
        else if (enter == "verify")
        {
            Console.Write("Id транзакції: ");
            displayService.PrintVerificationResult(center.Verify(Console.ReadLine() ?? ""));
        }
        else if (enter == "vcList")
        {
            //Список перевірених — звідси зручно копіювати Id
            foreach (var r in center.Log)
            {
                Console.WriteLine($"{r.TransactionId}  {r.Status,-7}  {r.Reason}");
            }
        }
        else if (enter == "vcReport")
        {
            displayService.PrintVerificationReport(center);
        }
        else if (enter == "forgeryTest")
        {
            //Рівень 3: Bob намагається підписати транзакцію від імені Alice
            var alice = GetWallet("Alice");
            var bob = GetWallet("Bob");

            //Спроба 1: адреса Alice як відправник, публічний ключ і підпис — Bob
            var forged1 = new Transaction(alice.Address, bob.Address, 30);
            forged1.SenderPublicKey = bob.PublicKey;
            forged1.Signature = bob.Sign(forged1.GetDataToSign());

            //Спроба 2: адреса І публічний ключ Alice, але підписує Bob своїм ключем
            var forged2 = new Transaction(alice.Address, bob.Address, 30);
            forged2.SenderPublicKey = alice.PublicKey;
            forged2.Signature = bob.Sign(forged2.GetDataToSign());

            //Справжня транзакція Alice
            var genuine = Tx("Alice", "Bob", 30);

            var cases = new[]
            {
        ("Bob: адреса Alice + свій ключ", forged1),
        ("Bob: ключ Alice + свій підпис", forged2),
        ("Справжня транзакція Alice", genuine)
    };

            Console.WriteLine("1) Наївна перевірка — тільки підпис (як без зв'язку адреса↔ключ):");
            foreach (var (name, tx) in cases)
            {
                Console.WriteLine($"   {name,-32} {(center.NaiveSignatureCheck(tx) ? "✔ прийнято" : "✘ відхилено")}");
            }

            Console.WriteLine("\n2) Повна перевірка TransactionService (адреса = ключ, підпис = дані):");
            foreach (var (name, tx) in cases)
            {
                var r = center.Submit(tx);
                Console.WriteLine($"   {name,-32} {(r.IsValid ? "✔ Valid" : "✘ Invalid")}  {r.Reason}");
            }
        }
        else if (enter == "reward")
        {
            var next = blockChain.Chain[blockChain.Chain.Count - 1].Index + 1;
            Console.WriteLine($"Наступний блок:            #{next}");
            Console.WriteLine($"Поточна винагорода:         {blockChain.GetCurrentReward()}");
            Console.WriteLine($"Наступний халвінг з блоку:  #{blockChain.GetNextHalvingBlock()} " +
                              $"(нагорода стане {blockChain.GetRewardForBlock(blockChain.GetNextHalvingBlock())})");

            //Скільки фактично отримали майнери за кожен блок
            Console.WriteLine("\nБлок | Нагорода (coinbase) | За правилом");
            foreach (var block in blockChain.Chain.Where(b => b.Index > 0))
            {
                var coinbase = block.Transactions.FirstOrDefault(t => t.IsCoinbase);
                Console.WriteLine($"{block.Index,4} | {coinbase?.Amount,19} | {blockChain.GetRewardForBlock(block.Index)}");
            }
        }
        else if (enter == "halvingTest")
        {
            //Окремий ланцюг з низькою складністю — щоб швидко намайнити 16 блоків
            var testChain = new BlockChain(2, autoAdjust: false);
            var miner = GetWallet("Alice").Address;
            decimal total = 0;

            Console.WriteLine("Блок | Нагорода | Усього намайнено");
            for (int i = 1; i <= 16; i++)
            {
                var r = await testChain.AddBlockAsync(new List<Transaction>(), miner);
                var reward = r.Block!.Transactions[0].Amount;
                total += reward;
                Console.WriteLine($"{r.Block.Index,4} | {reward,8} | {total}");
            }

            Console.WriteLine($"\nПоточна винагорода: {testChain.GetCurrentReward()}");
            Console.WriteLine($"Баланс Alice в тестовому ланцюгу: {testChain.GetBalance(miner)} (= сумі нагород)");
        }
        else if (enter == "merkle")
        {
            //Показати дерево Меркла блоку по рівнях
            var block = AskBlock(blockChain);
            if (block == null) continue;

            var levels = hashingService.GetMerkleLevels(block.Transactions);
            if (levels.Count == 0)
            {
                Console.WriteLine("Блок без транзакцій — Merkle Root порожній.");
                continue;
            }

            for (int level = 0; level < levels.Count; level++)
            {
                var title = level == 0 ? "Листя (хеші транзакцій)"
                          : level == levels.Count - 1 ? "Корінь"
                          : $"Рівень {level}";
                Console.WriteLine($"{title}:");
                Console.WriteLine("   " + string.Join("   ", levels[level].Select(h => h.Substring(0, 8) + "...")));
            }

            var root = levels[levels.Count - 1][0];
            Console.WriteLine($"\nMerkleRoot у блоці: {block.MerkleRoot}");
            Console.WriteLine($"Збігається з транзакціями: {(block.MerkleRoot == root ? "✔" : "✘")}");
        }
        else if (enter == "merkleTest")
        {
            //Окремий ланцюг, щоб не псувати основний
            var test = new BlockChain(2, autoAdjust: false);
            var alice = GetWallet("Alice").Address;

            await test.AddBlockAsync(new List<Transaction>(), alice);       //стартові кошти Alice
            await test.AddBlockAsync(new List<Transaction>
    {
        Tx("Alice", "Bob", 5), Tx("Alice", "Charlie", 3), Tx("Alice", "Dave", 2)
    }, alice);

            var block = test.Chain[2];   //блок з 4 транзакціями (coinbase + 3)

            void Show(string step)
            {
                var r = test.FindFirstInvalidBlock();
                Console.WriteLine($"{step,-42} {(r.IsValid ? "✔ валідний" : $"✘ {r.Error}")}");
            }

            Show("Чесний ланцюг");

            block.Transactions[1].Amount = 500;
            Show("1. Змінили суму транзакції");

            block.MerkleRoot = hashingService.ComputeMerkleRoot(block.Transactions);
            Show("2. + перерахували Merkle Root");

            block.Hash = hashingService.ComputeHash(block);
            Show("3. + перерахували Hash (без майнінгу)");

            var repair = test.RepairChain(2);
            Show($"4. Перемайнили блок (спроб: {repair.TotalAttempts})");
        }
        else if (enter == "audit")
        {
            Console.WriteLine("Запуск аудиту безпеки на тестовому ланцюгу...");
            var auditResults = await new SecurityAuditService().RunAsync();
            displayService.PrintSecurityAudit(auditResults);
        }
        else if (enter == "mempoolLog")
        {
            if (blockChain.MempoolLog.Count == 0)
            {
                Console.WriteLine("Журнал порожній.");
            }
            foreach (var line in blockChain.MempoolLog)
            {
                Console.WriteLine(line);
            }
        }
        else if (enter == "mempoolRulesTest")
        {
            //Окремий ланцюг; час життя 3 с замість 2 хв, щоб не чекати
            var test = new BlockChain(2, autoAdjust: false);
            test.MempoolMaxAge = TimeSpan.FromSeconds(3);
            var alice = GetWallet("Alice");
            var dave = GetWallet("Dave");
            await test.AddBlockAsync(new List<Transaction>(), alice.Address);   //стартові кошти
            await test.AddBlockAsync(new List<Transaction>(), dave.Address);

            void Show(string label, (bool isSuccess, string message) r) =>
                Console.WriteLine($"{label,-38} {(r.isSuccess ? "✔" : "✘")} {r.message}");

            //1. Повторна відправка підтвердженої транзакції
            Console.WriteLine("--- 1. Повтор підтвердженої ---");
            var daveTx = Tx("Dave", "Alice", 5);
            Show("Dave -> Alice 5", test.SubmitTransaction(daveTx));
            await test.MinePendingAsync(alice.Address);
            Show("Та сама транзакція ще раз", test.SubmitTransaction(daveTx));

            //2. Ліміт 3 вихідні на гаманець
            Console.WriteLine("\n--- 2. Ліміт вихідних ---");
            for (int i = 1; i <= 4; i++)
            {
                Show($"Alice -> Bob {i}", test.SubmitTransaction(Tx("Alice", "Bob", i)));
            }

            //3. Прострочення
            Console.WriteLine($"\n--- 3. Чекаємо {test.MempoolMaxAge.TotalSeconds + 1} с ---");
            await Task.Delay(test.MempoolMaxAge + TimeSpan.FromSeconds(1));
            foreach (var (tx, reason) in test.CleanupMempool())
            {
                Console.WriteLine($"🗑 {tx.Amount} монет: {reason}");
            }
            Console.WriteLine($"У mempool лишилось: {test.MempoolEntries.Count}");

            //4. Після прострочення ліміт звільнився
            Console.WriteLine("\n--- 4. Ліміт звільнився ---");
            Show("Alice -> Bob 7", test.SubmitTransaction(Tx("Alice", "Bob", 7)));

            //5. Транзакція потрапила в блок в обхід черги — черга її прибирає
            Console.WriteLine("\n--- 5. Підтверджена в обхід черги ---");
            var bypass = Tx("Dave", "Bob", 2);
            test.SubmitTransaction(bypass);
            test.AddBlock(new List<Transaction> { bypass }, dave.Address);
            foreach (var (tx, reason) in test.CleanupMempool())
            {
                Console.WriteLine($"🗑 {tx.Amount} монет: {reason}");
            }

            Console.WriteLine("\n--- Журнал ---");
            foreach (var line in test.MempoolLog)
            {
                Console.WriteLine(line);
            }
        }
        else if (enter == "proof")
        {
            //Завдання 2: доказ для будь-якої транзакції за Id
            Console.Write("Id транзакції: ");
            var id = (Console.ReadLine() ?? "").Trim();
            var proof = blockChain.GetMerkleProof(id);
            if (proof == null)
            {
                Console.WriteLine("Транзакцію не знайдено в жодному блоці (можливо, вона ще в mempool).");
                continue;
            }
            displayService.PrintMerkleProof(proof);
            var tx = blockChain.Chain[proof.BlockIndex].Transactions.First(t => t.Id == id);
            Console.WriteLine($"Перевірка: {(hashingService.VerifyMerkleProof(tx, proof, proof.MerkleRoot) ? "✔ транзакція є в блоці" : "✘ доказ не збігається")}");
        }
        else if (enter == "proofTest")
        {
            //Завдання 2: справжня проходить, змінена — ні
            var block = blockChain.Chain.Last(b => b.Transactions.Count >= 3);
            var original = block.Transactions[2];
            var proof = blockChain.GetMerkleProof(original.Id)!;
            var originalRoot = proof.MerkleRoot;
            displayService.PrintMerkleProof(proof);

            var genuine = CloneTransaction(original);
            Console.WriteLine($"\n1. Справжня транзакція ({genuine.Amount}): " +
                (hashingService.VerifyMerkleProof(genuine, proof, originalRoot) ? "✔ проходить" : "✘ не проходить"));

            var forged = CloneTransaction(original);
            forged.Amount = original.Amount * 100;
            Console.WriteLine($"2. Змінена після створення блоку ({forged.Amount}): " +
                (hashingService.VerifyMerkleProof(forged, proof, originalRoot) ? "✔ проходить" : "✘ не проходить"));
        }
        else if (enter == "integrity")
        {
            //Завдання 3: перевірка будь-якого блоку основного ланцюга
            var block = AskBlock(blockChain);
            if (block == null) continue;
            displayService.PrintIntegrityCheck(blockChain.CheckMerkleIntegrity(block));
            displayService.PrintCorruptedTransactions(blockChain.FindCorruptedTransactions(block));
        }
        else if (enter == "integrityTest")
        {
            //Завдання 3: блок з 8 транзакцій на окремому ланцюгу
            var test = new BlockChain(2, autoAdjust: false);
            foreach (var name in new[] { "Alice", "Bob", "Charlie" })
            {
                await test.AddBlockAsync(new List<Transaction>(), GetWallet(name).Address);   //стартові кошти
            }

            //7 переказів + coinbase = 8 транзакцій у блоці
            var created = await test.AddBlockAsync(new List<Transaction>
    {
        Tx("Alice", "Bob", 5), Tx("Bob", "Charlie", 4), Tx("Charlie", "Dave", 3), Tx("Alice", "Eve", 2),
        Tx("Bob", "Dave", 1), Tx("Charlie", "Alice", 6), Tx("Alice", "Charlie", 7)
    }, GetWallet("Dave").Address);

            var block = created.Block!;
            var originalRoot = block.MerkleRoot;   //зберігаємо початковий MerkleRoot
            Console.WriteLine($"\nБлок #{block.Index}: {block.Transactions.Count} транзакцій, MerkleRoot {originalRoot.Substring(0, 16)}...");

            Console.WriteLine("\n=== 0. Без змін ===");
            displayService.PrintIntegrityCheck(test.CheckMerkleIntegrity(block));
            displayService.PrintCorruptedTransactions(test.FindCorruptedTransactions(block));

            Console.WriteLine("\n=== 1. Змінили Amount однієї транзакції (позиція 3) ===");
            block.Transactions[3].Amount *= 10;
            displayService.PrintIntegrityCheck(test.CheckMerkleIntegrity(block));
            displayService.PrintCorruptedTransactions(test.FindCorruptedTransactions(block));

            Console.WriteLine("\n=== 2. Змінили ще дві (позиції 5 і 6) ===");
            block.Transactions[5].Amount += 100;
            block.Transactions[6].Amount = 0.01m;
            displayService.PrintIntegrityCheck(test.CheckMerkleIntegrity(block));
            displayService.PrintCorruptedTransactions(test.FindCorruptedTransactions(block));

            Console.WriteLine($"\nПочатковий MerkleRoot досі збережений: {originalRoot == block.MerkleRoot}");
        }
        else if (enter == "fullCheck")
        {
            displayService.PrintChainCheck(blockChain.FindFirstError());
        }
        else if (enter == "fullCheckTest")
        {
            //Однаковий тестовий ланцюг для кожного сценарію
            async Task<BlockChain> BuildTestChain()
            {
                var chain = new BlockChain(2, autoAdjust: false);
                foreach (var name in new[] { "Alice", "Bob", "Charlie" })
                {
                    await chain.AddBlockAsync(new List<Transaction>(), GetWallet(name).Address);   //блоки 1–3: стартові кошти
                }
                await chain.AddBlockAsync(new List<Transaction>
        {
            Tx("Alice", "Bob", 5), Tx("Bob", "Charlie", 3), Tx("Charlie", "Dave", 2)
        }, GetWallet("Eve").Address);                                                      //блок 4
                await chain.AddBlockAsync(new List<Transaction> { Tx("Dave", "Alice", 1) },
                    GetWallet("Eve").Address);                                                     //блок 5
                return chain;
            }

            void Run(string title, BlockChain chain)
            {
                Console.WriteLine($"\n=== {title} ===");
                displayService.PrintChainCheck(chain.FindFirstError());
            }

            var c0 = await BuildTestChain();
            Run("0. Чесний ланцюг", c0);

            var c1 = await BuildTestChain();
            c1.Chain[4].Transactions[2].Amount = 300;
            Run("1. Змінили суму транзакції (без перерахунку)", c1);

            var c2 = await BuildTestChain();
            c2.Chain[4].Transactions[2].Amount = 300;
            c2.RepairChain(4);
            Console.WriteLine($"\n(після перемайнінгу структурна перевірка IsChainValid = {c2.IsChainValid()})");
            Run("2. Змінили суму і перемайнили блоки", c2);

            var c3 = await BuildTestChain();
            c3.Chain[3].PreviousHash = new string('0', 64);
            Run("3. Розірвали зв'язок між блоками", c3);

            var c4 = await BuildTestChain();
            c4.Chain[4].Transactions[0].Amount = 1000;
            c4.RepairChain(4);
            Run("4. Майнер завищив собі нагороду і перемайнив", c4);

            var c5 = await BuildTestChain();
            c5.Chain[5].Transactions.Add(c5.Chain[4].Transactions[1]);
            c5.RepairChain(5);
            Run("5. Повтор старої транзакції в новому блоці", c5);

            var c6 = await BuildTestChain();
            c6.Chain[5].Transactions.Add(Tx("Dave", "Bob", 1000));
            c6.RepairChain(5);
            Run("6. Підписаний переказ без коштів", c6);
        }
        else if (enter == "peers")
        {
            if (p2p == null) { Console.WriteLine("Програма запущена не в P2P-режимі."); continue; }
            if (p2p.Peers.Count == 0) Console.WriteLine("Пірів немає.");
            foreach (var (ip, peerPort) in p2p.Peers)
            {
                Console.WriteLine($"{ip}:{peerPort}");
            }
        }
        else if (enter == "addPeer")
        {
            if (p2p == null) { Console.WriteLine("Програма запущена не в P2P-режимі."); continue; }
            Console.Write("IP піра (Enter — 127.0.0.1): ");
            var peerIp = (Console.ReadLine() ?? "").Trim();
            if (peerIp == "") peerIp = "127.0.0.1";
            Console.Write("Порт піра: ");
            if (int.TryParse(Console.ReadLine(), out var newPeerPort))
            {
                p2p.AddPeer(peerIp, newPeerPort);
            }
        }
        else if (enter == "sendFake")
        {
            //Атака "зловмисного вузла": чесно замайнений блок, але з нагородою 1000
            if (p2p == null) { Console.WriteLine("Програма запущена не в P2P-режимі."); continue; }
            var last = blockChain.Chain[blockChain.Chain.Count - 1];
            var fake = new Block
            {
                Index = last.Index + 1,
                TimeStamp = DateTime.UtcNow,
                PreviousHash = last.Hash,
                DifficultyAtMining = blockChain.Difficulty,
                Transactions = new List<Transaction> { Transaction.CreateCoinbaseTransaction(GetWallet("Eve").Address, 1000) }
            };
            fake.MerkleRoot = hashingService.ComputeMerkleRoot(fake.Transactions);
            fake.ReferenceTransactionHashes = fake.Transactions.Select(hashingService.ComputeLeafHash).ToList();
            new MiningService(hashingService).MineBlock(fake, fake.DifficultyAtMining);
            Console.WriteLine("Розсилаємо підроблений блок (у свій ланцюг НЕ додаємо)...");
            await p2p.BroadcastBlock(fake);
        }
        else if (enter == "sendTo")
        {
            //Рівень 2: переказ на будь-яку адресу, зокрема на гаманець іншої ноди
            Console.Write("Від (ім'я свого гаманця): ");
            var fromWallet = walletManager.FindByName(Console.ReadLine() ?? "");
            if (fromWallet == null)
            {
                Console.WriteLine("Гаманець не знайдено.");
                continue;
            }

            Console.Write("Адреса отримувача (40 символів): ");
            var toAddress = (Console.ReadLine() ?? "").Trim().ToLower();
            if (!WalletService.IsValidAddress(toAddress))
            {
                Console.WriteLine("✘ Неправильна адреса: потрібно рівно 40 символів 0-9, a-f.");
                continue;
            }

            var localOwner = walletManager.GetAll().FirstOrDefault(w => w.Address == toAddress);
            Console.WriteLine(localOwner != null
                ? $"Отримувач — локальний гаманець {localOwner.Name}"
                : "Отримувач — гаманець іншої ноди (на цьому вузлі невідомий)");

            Console.Write("Сума: ");
            if (!decimal.TryParse(Console.ReadLine(), out var sendAmount))
            {
                Console.WriteLine("Сума має бути числом.");
                continue;
            }

            try
            {
                var tx = transactionService.CreateTransaction(fromWallet, toAddress, sendAmount);
                var verification = center.Submit(tx);
                displayService.PrintVerificationResult(verification);

                if (verification.IsValid && p2p != null)
                {
                    await p2p.BroadcastTransaction(tx);
                    Console.WriteLine("Транзакцію поширено в мережу. Будь-яка нода може її замайнити ('add').");
                }
            }
            catch (ArgumentException ex)
            {
                Console.WriteLine($"Помилка: {ex.Message}");
            }
        }
        else if (enter == "balanceOf")
        {
            //Баланс будь-якої адреси за ланцюгом цього вузла
            Console.Write("Адреса: ");
            var addr = (Console.ReadLine() ?? "").Trim().ToLower();
            Console.WriteLine($"Баланс {addr}: {blockChain.GetBalance(addr)}");
        }
        else if (enter == "myIp")
        {
            //IP цього комп'ютера в локальній мережі — щоб повідомити іншій ноді
            var ips = System.Net.Dns.GetHostAddresses(System.Net.Dns.GetHostName())
                .Where(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork);
            foreach (var ip in ips)
            {
                Console.WriteLine(ip);
            }
        }
        else if (enter == "rebroadcast")
        {
            if (p2p == null) { Console.WriteLine("Програма запущена не в P2P-режимі."); continue; }
            Console.Write("Індекс блоку: ");
            if (int.TryParse(Console.ReadLine(), out var rbIndex))
            {
                await p2p.BroadcastBlockByIndex(rbIndex);
            }
        }
        else if (enter == "rebroadcastFrom")
        {
            if (p2p == null) { Console.WriteLine("Програма запущена не в P2P-режимі."); continue; }
            Console.Write("Починаючи з індексу: ");
            if (int.TryParse(Console.ReadLine(), out var fromIdx))
            {
                await p2p.RebroadcastFrom(fromIdx);
            }
        }
        else if (enter == "sync")
        {
            if (p2p == null) { Console.WriteLine("Програма запущена не в P2P-режимі."); continue; }
            await p2p.SyncWithNetwork();
        }
        else if (enter == "offline")
        {
            if (p2p == null) { Console.WriteLine("Програма запущена не в P2P-режимі."); continue; }
            p2p.IsOnline = false;
            Console.WriteLine("Вузол ОФЛАЙН: не приймає і не надсилає блоки (ланцюг і гаманці зберігаються).");
        }
        else if (enter == "online")
        {
            if (p2p == null) { Console.WriteLine("Програма запущена не в P2P-режимі."); continue; }
            p2p.IsOnline = true;
            Console.WriteLine($"Вузол ОНЛАЙН. Останній блок: #{blockChain.Chain[blockChain.Chain.Count - 1].Index}");
            await p2p.DiscoverPeers();   //поки нас не було, могли з'явитися нові вузли
            await p2p.SyncWithNetwork();   //повернулися в мережу — наздоганяємо
        }
        else if (enter == "sendFakeTx")
        {
            //Атака: підписуємо 1 монету, потім міняємо суму на 500 і розсилаємо без своєї перевірки
            if (p2p == null) { Console.WriteLine("Програма запущена не в P2P-режимі."); continue; }
            var fakeTx = transactionService.CreateTransaction(GetWallet("Alice"), GetWallet("Eve").Address, 1);
            fakeTx.Amount = 500;   //підпис був на суму 1 — тепер він не збігається
            Console.WriteLine("Розсилаємо підроблену транзакцію (у свій mempool НЕ додаємо)...");
            await p2p.BroadcastTransaction(fakeTx);
        }
        else if (enter == "getMempool")
        {
            if (p2p == null) { Console.WriteLine("Програма запущена не в P2P-режимі."); continue; }
            await p2p.RequestMempool();
        }
        else if (enter == "discover")
        {
            if (p2p == null) { Console.WriteLine("Програма запущена не в P2P-режимі."); continue; }
            await p2p.DiscoverPeers();
        }
        else
        {
            Console.WriteLine("Невідома команда. Пункти 0–9 або dev — список команд для тестів.");
        }
    }
}

//Питає номер блоку і повертає його (або null)
static Block? AskBlock(BlockChain chain)
{
    Console.Write("Номер блоку: ");
    if (!int.TryParse(Console.ReadLine(), out var index))
    {
        Console.WriteLine("Потрібне число.");
        return null;
    }

    var block = chain.FindBlockByIndex(index);
    if (block == null)
    {
        Console.WriteLine($"Блок #{index} не знайдено.");
    }
    return block;
}

//Копія транзакції з тими самими Id, часом і підписом (для демонстрації підробки)
static Transaction CloneTransaction(Transaction original)
{
    return new Transaction(original.From, original.To, original.Amount)
    {
        Id = original.Id,
        TimeStamp = original.TimeStamp,
        SenderPublicKey = original.SenderPublicKey,
        Signature = original.Signature,
        IsCoinbase = original.IsCoinbase
    };
}