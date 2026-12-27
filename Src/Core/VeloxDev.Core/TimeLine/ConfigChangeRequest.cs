namespace VeloxDev.TimeLine;

internal sealed class ConfigChangeRequest
{
    public int? TargetFPS;

    public void Reset()
    {
        TargetFPS = null;
    }
}
