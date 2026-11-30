using BlockChain_1.Models;

namespace BlockChain_1.Service
{
    //Транзакції, які чекають на включення в блок
    public class Mempool
    {
        private readonly List<MempoolEntry> _pending = new List<MempoolEntry>();
        private readonly List<string> _log = new List<string>();
        private readonly TransactionService _transactionService = new TransactionService();

        //Правила черги
        public int MaxPendingPerWallet { get; set; } = 3;
        public TimeSpan MaxAge { get; set; } = TimeSpan.FromMinutes(2);

        public int Count => _pending.Count;

        //Транзакції черги (знімок, лише для читання)
        public IReadOnlyList<Transaction> PendingTransactions =>
            _pending.Select(e => e.Transaction).ToList();

        //Записи з часом надходження
        public IReadOnlyList<MempoolEntry> Entries => _pending.AsReadOnly();

        //Журнал відхилень і видалень з причинами
        public IReadOnlyList<string> Log => _log.AsReadOnly();

        //Додати транзакцію в mempool
        public (bool isSuccess, string message) AddTransaction(Transaction transaction)
        {
            //Прострочені не займають місце і не рахуються в ліміт
            RemoveExpired();

            if (transaction.IsCoinbase)
            {
                return Reject(transaction, "Coinbase-транзакції не потрапляють у mempool");
            }

            var (isValid, error) = _transactionService.ValidateTransaction(transaction);
            if (!isValid)
            {
                return Reject(transaction, $"Транзакція недійсна: {error}");
            }

            if (_pending.Any(e => e.Transaction.Id == transaction.Id))
            {
                return Reject(transaction, "Транзакція вже є в mempool");
            }

            int outgoing = _pending.Count(e => e.Transaction.From == transaction.From);
            if (outgoing >= MaxPendingPerWallet)
            {
                return Reject(transaction,
                    $"Ліміт: гаманець уже має {outgoing} непідтверджені вихідні транзакції (максимум {MaxPendingPerWallet})");
            }

            _pending.Add(new MempoolEntry(transaction, DateTime.UtcNow));
            return (true, "Транзакцію додано в mempool");
        }

        //Видалити прострочені. Повертає видалені з причиною
        public List<(Transaction transaction, string reason)> RemoveExpired()
        {
            var now = DateTime.UtcNow;
            var expired = _pending.Where(e => now - e.AddedAt > MaxAge).ToList();

            return RemoveEntries(expired, e =>
                $"Прострочена: була в mempool {(now - e.AddedAt).TotalSeconds:F0} с (максимум {MaxAge.TotalSeconds:F0} с)");
        }

        //Видалити транзакції, які вже є в Blockchain (наприклад, потрапили туди в обхід черги)
        public List<(Transaction transaction, string reason)> RemoveConfirmed(Func<string, bool> isInChain)
        {
            var confirmed = _pending.Where(e => isInChain(e.Transaction.Id)).ToList();
            return RemoveEntries(confirmed, _ => "Вже підтверджена в Blockchain");
        }

        //Повторна перевірка всієї черги (наприклад, після заміни ланцюга).
        //check(транзакція, уже залишені) повертає null — залишити, або причину видалення
        public List<(Transaction transaction, string reason)> Revalidate(
            Func<Transaction, List<Transaction>, string?> check)
        {
            var removed = RemoveExpired();
            var kept = new List<Transaction>();
            var reasons = new Dictionary<MempoolEntry, string>();

            foreach (var entry in _pending)   //по черзі: раніша транзакція має пріоритет
            {
                var reason = check(entry.Transaction, kept);
                if (reason == null)
                {
                    kept.Add(entry.Transaction);
                }
                else
                {
                    reasons[entry] = reason;
                }
            }

            removed.AddRange(RemoveEntries(reasons.Keys.ToList(), e => reasons[e]));
            return removed;
        }

        //Перші maxCount транзакцій для наступного блоку (без видалення)
        public List<Transaction> Peek(int maxCount)
        {
            RemoveExpired();
            return _pending.Take(maxCount).Select(e => e.Transaction).ToList();
        }

        //Видалити транзакції, які потрапили в блок
        public void RemoveTransactions(List<Transaction> transactions)
        {
            var ids = transactions.Select(t => t.Id).ToHashSet();
            _pending.RemoveAll(e => ids.Contains(e.Transaction.Id));
        }

        public void Clear()
        {
            _log.Add($"{DateTime.Now:HH:mm:ss} ОЧИЩЕНО вручну: {_pending.Count} транзакцій");
            _pending.Clear();
        }

        //Відхилити із записом причини в журнал (використовує і BlockChain)
        public (bool isSuccess, string message) Reject(Transaction tx, string reason)
        {
            _log.Add($"{DateTime.Now:HH:mm:ss} ВІДХИЛЕНО {Short(tx.Id)}: {reason}");
            return (false, reason);
        }

        private List<(Transaction transaction, string reason)> RemoveEntries(
            List<MempoolEntry> entries, Func<MempoolEntry, string> getReason)
        {
            var removed = new List<(Transaction transaction, string reason)>();
            foreach (var entry in entries)
            {
                _pending.Remove(entry);
                var reason = getReason(entry);
                removed.Add((entry.Transaction, reason));
                _log.Add($"{DateTime.Now:HH:mm:ss} ВИДАЛЕНО {Short(entry.Transaction.Id)}: {reason}");
            }
            return removed;
        }

        private static string Short(string id)
        {
            return id.Length > 8 ? id.Substring(0, 8) + "..." : id;
        }
    }
}