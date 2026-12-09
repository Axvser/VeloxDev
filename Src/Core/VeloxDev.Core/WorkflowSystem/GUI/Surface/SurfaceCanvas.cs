namespace VeloxDev.WorkflowSystem;


/// <summary>
/// The computed canvas size of a workflow surface, passed to its content fragment so children
/// (e.g. an SVG link layer) can size themselves to the same canvas.
/// </summary>
public sealed record SurfaceCanvas(double Width, double Height);
