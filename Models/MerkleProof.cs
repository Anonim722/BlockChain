namespace BlockChain_1.Models
{
    //З якого боку стоїть сусідній хеш
    public enum SiblingPosition
    {
        Left,   //Hash(сусід + поточний)
        Right   //Hash(поточний + сусід)
    }

    //Один крок доказу
    public class MerkleProofStep
    {
        public string Hash { get; set; } = string.Empty;
        public SiblingPosition Position { get; set; }
    }

    //Доказ включення транзакції в блок
    public class MerkleProof
    {
        public string TransactionId { get; set; } = string.Empty;
        public int BlockIndex { get; set; }
        public string MerkleRoot { get; set; } = string.Empty;   //корінь із заголовка на момент створення доказу
        public int TotalTransactions { get; set; }
        public List<MerkleProofStep> Steps { get; set; } = new List<MerkleProofStep>();
    }
}