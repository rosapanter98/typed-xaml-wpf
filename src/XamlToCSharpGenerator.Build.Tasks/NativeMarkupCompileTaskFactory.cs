using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml;
using Microsoft.Build.Framework;

namespace XamlToCSharpGenerator.Build.Tasks;

/// <summary>Runs the installed WPF markup task with its original parameter contract.</summary>
public sealed class NativeMarkupCompileTaskFactory : ITaskFactory
{
    private readonly NativeBuildEngineProxyFactory proxyFactory = new();
    private Type? stockTaskType;
    private Dictionary<string, PropertyInfo>? properties;
    private TaskPropertyInfo[] parameters = Array.Empty<TaskPropertyInfo>();

    public string FactoryName => nameof(NativeMarkupCompileTaskFactory);

    public Type TaskType => stockTaskType != null && typeof(ICancelableTask).IsAssignableFrom(stockTaskType)
        ? typeof(NativeCancelableMarkupCompileTask)
        : typeof(NativeMarkupCompileTask);

    public bool Initialize(string taskName, IDictionary<string, TaskPropertyInfo> parameterGroup,
        string taskBody, IBuildEngine taskFactoryLoggingHost)
    {
        try
        {
            if (parameterGroup.Count != 0)
                throw new ArgumentException("Stock WPF task parameters must come from the installed task type.");

            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            var document = new XmlDocument { XmlResolver = null };
            using (var input = new StringReader(taskBody))
            using (var reader = XmlReader.Create(input, settings))
                document.Load(reader);

            var element = document.DocumentElement;
            if (element == null || element.Name != "StockTask" || element.NamespaceURI.Length != 0
                || element.ChildNodes.Cast<XmlNode>().Any(node => node.NodeType != XmlNodeType.Whitespace
                    && node.NodeType != XmlNodeType.SignificantWhitespace && node.NodeType != XmlNodeType.Comment)
                || element.Attributes.Cast<XmlAttribute>().Any(attribute => attribute.Name != "AssemblyFile"
                    && attribute.Name != "TypeName"))
                throw new ArgumentException("The task body must be a StockTask with AssemblyFile and TypeName attributes.");

            var assemblyPath = element.GetAttribute("AssemblyFile");
            var typeName = element.GetAttribute("TypeName");
            if (!Path.IsPathRooted(assemblyPath) || !File.Exists(assemblyPath))
                throw new ArgumentException("StockTask AssemblyFile must name the installed WPF task assembly by absolute path.");
            if (typeName != "Microsoft.Build.Tasks.Windows.MarkupCompilePass1"
                && typeName != "Microsoft.Build.Tasks.Windows.MarkupCompilePass2")
                throw new ArgumentException("StockTask TypeName must name a stock WPF markup compilation pass.");

            var type = Assembly.LoadFrom(assemblyPath).GetType(typeName, throwOnError: true)!;
            if (!typeof(ITask).IsAssignableFrom(type) || type.IsAbstract || type.GetConstructor(Type.EmptyTypes) == null)
                throw new ArgumentException("The installed WPF markup task must implement ITask and have a public default constructor.");

            var stockProperties = type.GetProperties(BindingFlags.Instance | BindingFlags.Public)
                .Where(property => property.GetIndexParameters().Length == 0)
                .ToDictionary(property => property.Name, StringComparer.OrdinalIgnoreCase);
            parameters = stockProperties.Values.Select(property => new TaskPropertyInfo(property.Name,
                property.PropertyType, property.IsDefined(typeof(OutputAttribute), inherit: true),
                property.IsDefined(typeof(RequiredAttribute), inherit: true))).ToArray();
            properties = stockProperties;
            stockTaskType = type;
            return true;
        }
        catch (Exception exception)
        {
            taskFactoryLoggingHost.LogErrorEvent(new BuildErrorEventArgs(null, "WXSG0310", null, 0, 0, 0, 0,
                "Cannot initialize the stock WPF task adapter: " + exception.Message, null, FactoryName));
            return false;
        }
    }

    public TaskPropertyInfo[] GetTaskParameters() => (TaskPropertyInfo[])parameters.Clone();

    public ITask CreateTask(IBuildEngine taskFactoryLoggingHost)
    {
        if (stockTaskType == null || properties == null)
            throw new InvalidOperationException("The stock WPF task factory has not been initialized.");

        var stockTask = (ITask)Activator.CreateInstance(stockTaskType)!;
        return stockTask is ICancelableTask cancellable
            ? new NativeCancelableMarkupCompileTask(stockTask, cancellable, properties, proxyFactory)
            : new NativeMarkupCompileTask(stockTask, properties, proxyFactory);
    }

    public void CleanupTask(ITask task)
    {
        // AssemblyTaskFactory does not dispose stock task instances either. The
        // stock task remains responsible for its normal Execute lifetime.
    }
}
