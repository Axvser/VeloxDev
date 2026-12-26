using System.Text.Json;

namespace VeloxDev.WebAssembly
{

    internal sealed class WebHitTestLinkResult
    {
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.Never)]
        public string? LinkId { get; set; }
    }
}
