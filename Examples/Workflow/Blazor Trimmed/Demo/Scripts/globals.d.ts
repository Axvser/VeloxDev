// Global functions Blazor invokes through JS interop.
interface Window {
    copyWorkflowInfo(text: unknown): boolean;
}
