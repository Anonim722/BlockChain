using System.Text.Json;

namespace BlockChain_1.Models
{
    //Повідомлення між вузлами: тип + довільні дані у форматі JSON
    public class NetworkMessage
    {
        public string Type { get; set; } = string.Empty;   //"BLOCK" тощо
        public JsonElement Data { get; set; }              //сам блок у вигляді JSON

        //Порт, на якому слухає відправник — щоб йому можна було відповісти
        public int SenderPort { get; set; }
    }
}