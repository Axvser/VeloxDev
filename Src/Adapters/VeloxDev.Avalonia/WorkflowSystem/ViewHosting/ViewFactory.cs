using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using System;
using System.Collections.Generic;
using VeloxDev.WorkflowSystem;

namespace VeloxDev.WorkflowSystem.ViewHosting;

/// <summary>Resolves an Avalonia view for one workflow item and caches the template by runtime type.</summary>
/// <remarks>
/// The per-type cache is LRU-bounded. A graph has a handful of component runtime types, so a normal graph
/// never reaches the cap and never re-resolves; the cap only stops an unbounded stream of runtime types from
/// growing the cache without limit. Least-recently-used (not insertion order) keeps a type that is created
/// every batch resident while cold types are evicted first.
/// </remarks>
public sealed class ViewFactory : IViewFactory<IWorkflowComponent, Control>
{
    // Mirrored by AvaloniaRefreshProbe.TemplateCacheCapacity in the audit benchmark.
    private const int TemplateCacheCapacity = 256;

    private sealed class TemplateEntry
    {
        public TemplateEntry(Type key, IDataTemplate template)
        {
            Key = key;
            Template = template;
        }

        public Type Key { get; }

        public IDataTemplate Template { get; }

        // Toward the newest / oldest end of the recency list.
        public TemplateEntry? Newer { get; set; }

        public TemplateEntry? Older { get; set; }
    }

    private readonly Panel _panel;
    private readonly IDataTemplate? _templateSelector;
    private readonly Dictionary<Type, TemplateEntry> _templates = [];
    private TemplateEntry? _newest;
    private TemplateEntry? _oldest;

    /// <summary>Creates a factory that resolves templates from <paramref name="panel"/> and an optional selector.</summary>
    /// <param name="panel">The panel whose data templates and parent chain are searched.</param>
    /// <param name="templateSelector">The selector consulted first, or <see langword="null"/> to use the panel's templates only.</param>
    /// <exception cref="ArgumentNullException"><paramref name="panel"/> is <see langword="null"/>.</exception>
    public ViewFactory(Panel panel, IDataTemplate? templateSelector)
    {
        _panel = panel ?? throw new ArgumentNullException(nameof(panel));
        _templateSelector = templateSelector;
    }

    /// <inheritdoc />
    public bool WantsItem(IWorkflowComponent item) => true;

    /// <inheritdoc />
    public Control? CreateView(IWorkflowComponent item)
    {
        if (!FindTemplate(item, out var template))
        {
            return null;
        }

        return template?.Build(item) as Control;
    }

    private bool FindTemplate(object context, out IDataTemplate? template)
    {
        var contextType = context.GetType();
        if (TryGetTemplate(contextType, out template))
        {
            return true;
        }

        if (_templateSelector?.Match(context) == true)
        {
            template = _templateSelector;
            CacheTemplate(contextType, template);
            return true;
        }

        if (TryFindTemplateIn(_panel.DataTemplates, context, out template))
        {
            CacheTemplate(contextType, template!);
            return true;
        }

        var parent = _panel.Parent;
        while (parent is Control control)
        {
            if (TryFindTemplateIn(control.DataTemplates, context, out template))
            {
                CacheTemplate(contextType, template!);
                return true;
            }

            parent = parent.Parent;
        }

        if (Application.Current?.DataTemplates is { Count: > 0 } appTemplates &&
            TryFindTemplateIn(appTemplates, context, out template))
        {
            CacheTemplate(contextType, template!);
            return true;
        }

        template = null;
        return false;
    }

    private bool TryGetTemplate(Type contextType, out IDataTemplate? template)
    {
        if (_templates.TryGetValue(contextType, out var entry))
        {
            Touch(entry);
            template = entry.Template;
            return true;
        }

        template = null;
        return false;
    }

    private void CacheTemplate(Type contextType, IDataTemplate template)
    {
        if (_templates.TryGetValue(contextType, out var existing))
        {
            Touch(existing);
            return;
        }

        var entry = new TemplateEntry(contextType, template);
        _templates.Add(contextType, entry);
        entry.Older = _newest;
        if (_newest is not null)
        {
            _newest.Newer = entry;
        }

        _newest = entry;
        _oldest ??= entry;

        if (_templates.Count <= TemplateCacheCapacity || _oldest is null)
        {
            return;
        }

        var evicted = _oldest;
        _oldest = evicted.Newer;
        if (_oldest is not null)
        {
            _oldest.Older = null;
        }

        _templates.Remove(evicted.Key);
        evicted.Newer = null;
        evicted.Older = null;
    }

    private void Touch(TemplateEntry entry)
    {
        if (ReferenceEquals(entry, _newest))
        {
            return;
        }

        // Unlink from its current place.
        if (entry.Older is not null)
        {
            entry.Older.Newer = entry.Newer;
        }
        else
        {
            _oldest = entry.Newer;
        }

        if (entry.Newer is not null)
        {
            entry.Newer.Older = entry.Older;
        }

        // Link at the newest end.
        entry.Older = _newest;
        entry.Newer = null;
        if (_newest is not null)
        {
            _newest.Newer = entry;
        }

        _newest = entry;
    }

    private static bool TryFindTemplateIn(
        IList<IDataTemplate>? templates,
        object context,
        out IDataTemplate? template)
    {
        template = null;
        if (templates is null)
        {
            return false;
        }

        foreach (var candidate in templates)
        {
            if (candidate.Match(context))
            {
                template = candidate;
                return true;
            }
        }

        return false;
    }
}
