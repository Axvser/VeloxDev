// VeloxDev customization: The card's shape lives in the markup; add code here only when a gesture needs it.
using System.Diagnostics.CodeAnalysis;
using Jalium.UI.Controls;

namespace TemplateNamespace;

[UnconditionalSuppressMessage("Trimming", "IL2111", Justification = "ILLink.Descriptors.xml preserves Jalium.UI.Controls.VirtualizingStackPanel's public parameterless constructor.")]
[UnconditionalSuppressMessage("Trimming", "IL2110", Justification = "The only ItemsPanelTemplate.PanelType is VirtualizingStackPanel, preserved by ILLink.Descriptors.xml and the constructor's DynamicDependency.")]
public partial class TemplateClass : UserControl
{
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor, typeof(VirtualizingStackPanel))]
    public TemplateClass() => InitializeComponent();
}
