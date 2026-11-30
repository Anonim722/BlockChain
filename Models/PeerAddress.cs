namespace BlockChain_1.Models
{
    //Адреса вузла для передачі по мережі
    public class PeerAddress
    {
        public string Ip { get; set; } = string.Empty;
        public int Port { get; set; }
    }
}