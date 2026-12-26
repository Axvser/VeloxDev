using System.Text.Json;

namespace VeloxDev.WebAssembly
{

    internal sealed class WebMinimapResult
    {
        public double MinimapX { get; set; }
        public double MinimapY { get; set; }
        public double MinimapWidth { get; set; }
        public double MinimapHeight { get; set; }
        public double ContentLeft { get; set; }
        public double ContentTop { get; set; }
        public double ContentWidth { get; set; }
        public double ContentHeight { get; set; }
        public double OriginX { get; set; }
        public double OriginY { get; set; }
        public double Scale { get; set; }
        public double ViewportX { get; set; }
        public double ViewportY { get; set; }
        public double ViewportWidth { get; set; }
        public double ViewportHeight { get; set; }
        public double MappedViewportX { get; set; }
        public double MappedViewportY { get; set; }
        public double MappedViewportWidth { get; set; }
        public double MappedViewportHeight { get; set; }
        public bool HasSelectionFrame { get; set; }
        public double SelectionX { get; set; }
        public double SelectionY { get; set; }
        public double SelectionWidth { get; set; }
        public double SelectionHeight { get; set; }
        public double MappedSelectionX { get; set; }
        public double MappedSelectionY { get; set; }
        public double MappedSelectionWidth { get; set; }
        public double MappedSelectionHeight { get; set; }
        public List<WebMinimapNodeDto> Nodes { get; set; } = new();
        public double? LocalX { get; set; }
        public double? LocalY { get; set; }
        public double? ScrollX { get; set; }
        public double? ScrollY { get; set; }
    }
}
