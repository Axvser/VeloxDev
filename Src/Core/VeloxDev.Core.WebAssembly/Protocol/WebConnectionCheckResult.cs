using System.Text.Json;

namespace VeloxDev.WebAssembly
{

    internal sealed class WebConnectionCheckResult
    {
        public bool Valid { get; set; }
        public int Reason { get; set; }
        public string ReasonName { get; set; } = string.Empty;
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.Never)]
        public string? Message { get; set; }
    }
}
