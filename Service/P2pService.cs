using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using BlockChain_1.Models;

namespace BlockChain_1.Service
{
    //Вузол P2P-мережі: приймає та розсилає блоки по TCP
    public class P2pService
    {
        private readonly BlockChain _chain;
        private readonly TcpListener _listener;
        private readonly int _port;
        private readonly List<(string ip, int port)> _peers = new List<(string ip, int port)>();

        public P2pService(BlockChain chain, int port)
        {
            _chain = chain;
            _port = port;
            //Loopback — тільки цей комп'ютер (без запиту брандмауера). Для справжньої мережі — IPAddress.Any
            _listener = new TcpListener(IPAddress.Loopback, port);
        }

        public IReadOnlyList<(string ip, int port)> Peers => _peers.AsReadOnly();

        public void AddPeer(string ip, int port)
        {
            if (port == _port)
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

        //Розіслати блок усім пірам
        public async Task BroadcastBlock(Block block)
        {
            var message = new NetworkMessage
            {
                Type = "BLOCK",
                Data = JsonSerializer.SerializeToElement(block)
            };
            var json = JsonSerializer.Serialize(message);

            foreach (var peer in _peers.ToList())
            {
                try
                {
                    using var client = new TcpClient();
                    await client.ConnectAsync(peer.ip, peer.port);
                    using var writer = new StreamWriter(client.GetStream());
                    await writer.WriteLineAsync(json);   //одне повідомлення = один рядок
                    await writer.FlushAsync();
                    Console.WriteLine($"[P2P] Блок #{block.Index} надіслано на {peer.ip}:{peer.port}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[P2P] Не вдалося надіслати на {peer.ip}:{peer.port}: {ex.Message}");
                }
            }
        }

        //Слухати вхідні з'єднання (працює у фоні весь час)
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
                    using var reader = new StreamReader(client.GetStream());
                    var json = await reader.ReadLineAsync();
                    if (json == null) continue;

                    var message = JsonSerializer.Deserialize<NetworkMessage>(json);
                    if (message != null)
                    {
                        await ProcessMessage(message);
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[P2P] Помилка обробки повідомлення: {ex.Message}");
                }
            }
        }

        private async Task ProcessMessage(NetworkMessage message)
        {
            switch (message.Type)
            {
                case "BLOCK":
                    var block = JsonSerializer.Deserialize<Block>(message.Data);
                    if (block == null) return;

                    //Такий блок уже є (наприклад, наш власний повернувся від сусіда) — не обробляємо і не пересилаємо
                    if (_chain.Chain.Any(b => b.Hash == block.Hash)) return;

                    var (ok, reason) = _chain.TryAddBlock(block);
                    if (ok)
                    {
                        Console.WriteLine($"\n[P2P] Отримано і додано блок #{block.Index}");
                        await BroadcastBlock(block);   //передаємо далі (gossip)
                    }
                    else
                    {
                        Console.WriteLine($"\n[P2P] Блок #{block.Index} відхилено: {reason}");
                    }
                    break;

                default:
                    Console.WriteLine($"[P2P] Невідомий тип повідомлення: {message.Type}");
                    break;
            }
        }
    }
}