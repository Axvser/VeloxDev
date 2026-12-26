using System.Text.Json;

namespace VeloxDev.WebAssembly
{

    internal sealed class WebHitTestSlotResult
    {
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.Never)]
        public string? SlotId { get; set; }

        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.Never)]
        public string? NodeId { get; set; }
    }
}
