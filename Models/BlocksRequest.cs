namespace BlockChain_1.Models
{
    //Запит "надішли мені блоки, починаючи з FromIndex"
    public class BlocksRequest
    {
        public int FromIndex { get; set; }
    }
}