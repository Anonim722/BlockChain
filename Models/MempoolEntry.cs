namespace BlockChain_1.Models
{
    //Запис у mempool: транзакція + час, коли вона туди надійшла
    public class MempoolEntry
    {
        public Transaction Transaction { get; }
        public DateTime AddedAt { get; }

        public MempoolEntry(Transaction transaction, DateTime addedAt)
        {
            Transaction = transaction;
            AddedAt = addedAt;
        }
    }
}