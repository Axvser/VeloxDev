using System.Text.Json;

namespace VeloxDev.WebAssembly
{

    internal sealed class WebConnectionCheckRequest
    {
        public string? SessionId { get; set; }
        public string? SenderId { get; set; }
        public string? ReceiverId { get; set; }
    }
}
