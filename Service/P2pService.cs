using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using BlockChain_1.Models;

namespace BlockChain_1.Service
{
    //Вузол P2P-мережі: розсилає, приймає та відновлює блоки
    public class P2pService
    {
        private readonly BlockChain _chain;
        private readonly TcpListener _listener;
        private readonly int _port;
        private readonly List<(string ip, int port)> _peers = new List<(string ip, int port)>();

        //false — вузол "відключений": не приймає і не надсилає (імітація втрати зв'язку)
        public bool IsOnline { get; set; } = true;

        public P2pService(BlockChain chain, int port)
        {
            _chain = chain;
            _port = port;
            _listener = new TcpListener(IPAddress.Any, port);
        }

        public IReadOnlyList<(string ip, int port)> Peers => _peers.AsReadOnly();

        public void AddPeer(string ip, int port)
        {
            if (port == _port && (ip == "127.0.0.1" || ip == "localhost"))
            {
                Console.WriteLine("[P2P] Не можна додати самого себе.");
                return;
            }
            if (!_peers.Exists(p => p.ip == ip && p.port == port))
            {
                _peers.Add((ip, port));
                Console.WriteLine($"[P2P] Новий пір: {ip}:{port}");
            }
        }

        // ===== Надсилання =====

        //Надіслати одне повідомлення одному піру
        private async Task<bool> SendAsync((string ip, int port) peer, NetworkMessage message)
        {
            if (!IsOnline)
            {
                Console.WriteLine($"[P2P] Офлайн — не надсилаємо на {peer.ip}:{peer.port}");
                return false;
            }

            message.SenderPort = _port;
            var json = JsonSerializer.Serialize(message);

            try
            {
                using var client = new TcpClient();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await client.ConnectAsync(peer.ip, peer.port, timeout.Token);   //не чекаємо вічно на вимкнену ноду
                using var writer = new StreamWriter(client.GetStream());
                await writer.WriteLineAsync(json);
                await writer.FlushAsync();
                return true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[P2P] Не вдалося надіслати на {peer.ip}:{peer.port}: {ex.Message}");
                return false;
            }
        }

        private static NetworkMessage BlockMessage(Block block)
        {
            return new NetworkMessage { Type = "BLOCK", Data = JsonSerializer.SerializeToElement(block) };
        }

        //Розіслати блок усім пірам
        public async Task BroadcastBlock(Block block)
        {
            foreach (var peer in _peers.ToList())
            {
                if (await SendAsync(peer, BlockMessage(block)))
                {
                    Console.WriteLine($"[P2P] Блок #{block.Index} надіслано на {peer.ip}:{peer.port}");
                }
            }
        }

        //Розіслати транзакцію всім пірам, крім того, від кого її отримали
        public async Task BroadcastTransaction(Transaction tx, (string ip, int port)? except = null)
        {
            var message = new NetworkMessage
            {
                Type = "TRANSACTION",
                Data = JsonSerializer.SerializeToElement(tx)
            };

            foreach (var peer in _peers.ToList())
            {
                if (except.HasValue && peer == except.Value) continue;   //назад відправнику не шлемо

                if (await SendAsync(peer, message))
                {
                    Console.WriteLine($"[P2P] Транзакцію {tx.Id[..8]} надіслано на {peer.ip}:{peer.port}");
                }
            }
        }

        //Рівень 3: повторно розіслати блок за індексом
        public async Task BroadcastBlockByIndex(int index)
        {
            var block = _chain.FindBlockByIndex(index);
            if (block == null)
            {
                Console.WriteLine($"[P2P] Блоку #{index} немає в ланцюгу.");
                return;
            }
            Console.WriteLine($"[P2P] Повторне поширення блоку #{index}");
            await BroadcastBlock(block);
        }

        //Рівень 3: повторно розіслати всі блоки, починаючи з індексу (по порядку)
        public async Task RebroadcastFrom(int startIndex)
        {
            var last = _chain.Chain[_chain.Chain.Count - 1].Index;
            for (int i = Math.Max(1, startIndex); i <= last; i++)
            {
                await BroadcastBlockByIndex(i);
            }
        }

        //Попросити в усіх пірів блоки, яких у нас немає
        public async Task RequestMissingBlocks()
        {
            var fromIndex = _chain.Chain[_chain.Chain.Count - 1].Index + 1;
            var message = new NetworkMessage
            {
                Type = "GET_BLOCKS",
                Data = JsonSerializer.SerializeToElement(new BlocksRequest { FromIndex = fromIndex })
            };
            foreach (var peer in _peers.ToList())
            {
                if (await SendAsync(peer, message))
                {
                    Console.WriteLine($"[P2P] Запитано блоки з #{fromIndex} у {peer.ip}:{peer.port}");
                }
            }
        }

        // ===== Приймання =====

        public async Task ListenAsync()
        {
            try
            {
                _listener.Start();
            }
            catch (SocketException ex)
            {
                Console.WriteLine($"[P2P] Не вдалося зайняти порт {_port}: {ex.Message}");
                return;
            }
            Console.WriteLine($"[P2P] Вузол слухає порт {_port}");

            while (true)
            {
                using var client = await _listener.AcceptTcpClientAsync();
                try
                {
                    var remoteIp = ((IPEndPoint)client.Client.RemoteEndPoint!).Address.ToString();

                    using var reader = new StreamReader(client.GetStream());
                    var json = await reader.ReadLineAsync();
                    if (json == null) continue;

                    if (!IsOnline)
                    {
                        Console.WriteLine($"\n[P2P] Офлайн — повідомлення від {remoteIp} пропущено");
                        continue;
                    }

                    var message = JsonSerializer.Deserialize<NetworkMessage>(json);
                    if (message != null)
                    {
                        await ProcessMessage(message, remoteIp);
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[P2P] Помилка обробки повідомлення: {ex.Message}");
                }
            }
        }

        private async Task ProcessMessage(NetworkMessage message, string remoteIp)
        {
            var sender = (remoteIp, message.SenderPort);

            //Запам'ятовуємо того, хто нам пише — він теж вузол мережі
            if (message.SenderPort > 0 && !_peers.Exists(p => p.ip == remoteIp && p.port == message.SenderPort))
            {
                AddPeer(remoteIp, message.SenderPort);
            }

            switch (message.Type)
            {
                case "BLOCK":
                    var block = JsonSerializer.Deserialize<Block>(message.Data);
                    if (block == null) return;

                    //Уже маємо — не обробляємо і не пересилаємо
                    if (_chain.Chain.Any(b => b.Hash == block.Hash)) return;

                    //Блок "з майбутнього": ми щось пропустили — просимо відсутні у відправника
                    var expected = _chain.Chain[_chain.Chain.Count - 1].Index + 1;
                    if (block.Index > expected)
                    {
                        Console.WriteLine($"\n[P2P] Отримано блок #{block.Index}, а очікувався #{expected}: " +
                                          $"пропущено #{expected}..#{block.Index - 1}. Запитуємо у {remoteIp}:{message.SenderPort}");
                        var request = new NetworkMessage
                        {
                            Type = "GET_BLOCKS",
                            Data = JsonSerializer.SerializeToElement(new BlocksRequest { FromIndex = expected })
                        };
                        await SendAsync(sender, request);
                        return;
                    }

                    var (ok, reason) = _chain.TryAddBlock(block);
                    if (ok)
                    {
                        Console.WriteLine($"\n[P2P] Отримано і додано блок #{block.Index}");
                        await BroadcastBlock(block);   //gossip
                    }
                    else
                    {
                        Console.WriteLine($"\n[P2P] Блок #{block.Index} відхилено: {reason}");
                    }
                    break;

                case "GET_BLOCKS":
                    var req = JsonSerializer.Deserialize<BlocksRequest>(message.Data);
                    if (req == null) return;

                    var lastIndex = _chain.Chain[_chain.Chain.Count - 1].Index;
                    if (req.FromIndex > lastIndex)
                    {
                        Console.WriteLine($"\n[P2P] {remoteIp}:{message.SenderPort} просить з #{req.FromIndex}, але в нас останній #{lastIndex}");
                        return;
                    }

                    Console.WriteLine($"\n[P2P] Надсилаємо блоки #{req.FromIndex}..#{lastIndex} на {remoteIp}:{message.SenderPort}");
                    for (int i = req.FromIndex; i <= lastIndex; i++)
                    {
                        var b = _chain.FindBlockByIndex(i);
                        if (b != null)
                        {
                            await SendAsync(sender, BlockMessage(b));
                        }
                    }
                    break;

                case "TRANSACTION":
                    var tx = JsonSerializer.Deserialize<Transaction>(message.Data);
                    if (tx == null) return;

                    //Уже знаємо цю транзакцію — не дублюємо і не пересилаємо (кінець "кола")
                    if (_chain.IsInMempool(tx.Id) || _chain.IsAlreadyInChain(tx.Id)) return;

                    //Нода САМА перевіряє транзакцію: підпис, адреса, баланс, ліміти mempool
                    var (added, txMessage) = _chain.SubmitTransaction(tx);
                    if (added)
                    {
                        Console.WriteLine($"\n[P2P] Отримано транзакцію {tx.Id[..8]} ({tx.Amount} монет) від " +
                                          $"{remoteIp}:{message.SenderPort} → додано в mempool");
                        await BroadcastTransaction(tx, sender);   //gossip далі, крім відправника
                    }
                    else
                    {
                        Console.WriteLine($"\n[P2P] Транзакцію {tx.Id[..8]} відхилено: {txMessage}");
                    }
                    break;
                default:
                    Console.WriteLine($"[P2P] Невідомий тип повідомлення: {message.Type}");
                    break;
            }
        }
    }
}