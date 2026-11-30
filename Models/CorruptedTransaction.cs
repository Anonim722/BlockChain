namespace BlockChain_1.Models
{
    //Знайдена пошкоджена транзакція
    public class CorruptedTransaction
    {
        public string TransactionId { get; set; } = string.Empty;
        public int Position { get; set; }                 //позиція у блоці (0 — coinbase)
        public string OriginalHash { get; set; } = string.Empty;
        public string CurrentHash { get; set; } = string.Empty;
    }
}