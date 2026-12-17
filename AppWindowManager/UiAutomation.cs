using System.Runtime.InteropServices;

namespace AppWindowManager;

/// <summary>
/// UI Automation, the accessibility interface Windows 11 lists its taskbar's buttons through, called through Windows'
/// own COM interface (UIAutomationCore). The managed client, System.Windows.Automation, would bring all of WPF with it.
/// Only the calls the app makes are named; the others keep their places in the interfaces' tables as placeholders.
/// </summary>
internal static class UiAutomation
{
    public const int BoundingRectangleProperty = 30001;
    public const int ControlTypeProperty = 30003;
    public const int NameProperty = 30005;
    public const int AutomationIdProperty = 30011;
    public const int ClassNameProperty = 30012;

    public const int ScopeDescendants = 4;
    public const int ScopeSubtree = 7;

    // AutomationElementMode_None: the elements found only carry the properties asked for.
    public const int ElementModeNone = 0;

    private static readonly Lazy<IUIAutomation> Instance = new(() => (IUIAutomation)new CUIAutomation());

    // The names of the control types, from UIA_ButtonControlTypeId (50000) on.
    private static readonly string[] ControlTypes =
    [
        "Button", "Calendar", "CheckBox", "ComboBox", "Edit", "Hyperlink", "Image", "ListItem", "List", "Menu", "MenuBar",
        "MenuItem", "ProgressBar", "RadioButton", "ScrollBar", "Slider", "Spinner", "StatusBar", "Tab", "TabItem", "Text",
        "ToolBar", "ToolTip", "Tree", "TreeItem", "Custom", "Group", "Thumb", "DataGrid", "DataItem", "Document",
        "SplitButton", "Window", "Pane", "Header", "HeaderItem", "Table", "TitleBar", "Separator", "SemanticZoom", "AppBar",
    ];

    /// <summary>UI Automation, made once and shared: it can be called from any thread but the UI thread.</summary>
    public static IUIAutomation Automation => Instance.Value;

    /// <summary>
    /// A UI Automation of its own, for reading a window afresh: what one learns about a window it may keep, such as
    /// that a window had no content yet.
    /// </summary>
    public static IUIAutomation Create() => (IUIAutomation)new CUIAutomation();

    /// <summary>Like <see cref="Create"/>, but Windows 8's UI Automation object, which some providers answer differently.</summary>
    public static IUIAutomation CreateWindows8() => (IUIAutomation)new CUIAutomation8();

    /// <summary>A control type's name, such as "Button" for 50000.</summary>
    public static string ControlTypeName(object? value) =>
        value is int id && id - 50000 is var index && index >= 0 && index < ControlTypes.Length
            ? ControlTypes[index]
            : $"ControlType {value}";

    /// <summary>A property's value as text: empty when the element has none.</summary>
    public static string Text(object? value) => value as string ?? "";

    /// <summary>A bounding rectangle's value, as left, top, width and height; empty when the element has none.</summary>
    public static Rectangle Bounds(object? value) =>
        value is double[] { Length: 4 } r ? new Rectangle((int)r[0], (int)r[1], (int)r[2], (int)r[3]) : Rectangle.Empty;

    [ComImport]
    [Guid("ff48dba4-60ef-4201-aa87-54103eef594e")]
    private class CUIAutomation;

    [ComImport]
    [Guid("e22ad333-b25f-460c-83d0-0581107395c9")]
    private class CUIAutomation8;
}

[ComImport]
[Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomation
{
    void CompareElements();
    void CompareRuntimeIds();
    IUIAutomationElement GetRootElement();
    IUIAutomationElement ElementFromHandle(IntPtr hwnd);
    IUIAutomationElement? ElementFromPoint(NativeMethods.POINT point);
    void GetFocusedElement();
    void GetRootElementBuildCache();
    void ElementFromHandleBuildCache();
    void ElementFromPointBuildCache();
    void GetFocusedElementBuildCache();
    void CreateTreeWalker();
    IUIAutomationTreeWalker GetControlViewWalker();
    void GetContentViewWalker();
    IUIAutomationTreeWalker GetRawViewWalker();
    void GetRawViewCondition();
    void GetControlViewCondition();
    void GetContentViewCondition();
    IUIAutomationCacheRequest CreateCacheRequest();
    IUIAutomationCondition CreateTrueCondition();
    void CreateFalseCondition();
    IUIAutomationCondition CreatePropertyCondition(int propertyId, [MarshalAs(UnmanagedType.Struct)] object value);
    void CreatePropertyConditionEx();
    void CreateAndCondition();
    void CreateAndConditionFromArray();
    void CreateAndConditionFromNativeArray();
    void CreateOrCondition();
    void CreateOrConditionFromArray();
    void CreateOrConditionFromNativeArray();
    void CreateNotCondition();
    void AddAutomationEventHandler(
        int eventId, IUIAutomationElement element, int scope, IUIAutomationCacheRequest? cacheRequest,
        IUIAutomationEventHandler handler);
    void RemoveAutomationEventHandler();
    void AddPropertyChangedEventHandlerNativeArray();
    void AddPropertyChangedEventHandler();
    void RemovePropertyChangedEventHandler();
    void AddStructureChangedEventHandler(
        IUIAutomationElement element, int scope, IUIAutomationCacheRequest? cacheRequest,
        IUIAutomationStructureChangedEventHandler handler);
    void RemoveStructureChangedEventHandler();
    void AddFocusChangedEventHandler(IUIAutomationCacheRequest? cacheRequest, IUIAutomationFocusChangedEventHandler handler);
    void RemoveFocusChangedEventHandler();
    void RemoveAllEventHandlers();
}

[ComImport]
[Guid("146c3c17-f12e-4e22-8c27-f894b9b79c69")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationEventHandler
{
    void HandleAutomationEvent(IUIAutomationElement sender, int eventId);
}

[ComImport]
[Guid("e81d1b4e-11c5-42f8-9754-e7036c79f054")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationStructureChangedEventHandler
{
    void HandleStructureChangedEvent(
        IUIAutomationElement sender, int changeType,
        [MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_I4)] int[]? runtimeId);
}

[ComImport]
[Guid("c270f6b5-5c69-4290-9745-7a7f97169468")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationFocusChangedEventHandler
{
    void HandleFocusChangedEvent(IUIAutomationElement sender);
}

[ComImport]
[Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationElement
{
    void SetFocus();
    void GetRuntimeId();
    void FindFirst();
    IUIAutomationElementArray FindAll(int scope, IUIAutomationCondition condition);
    void FindFirstBuildCache();
    IUIAutomationElementArray FindAllBuildCache(int scope, IUIAutomationCondition condition, IUIAutomationCacheRequest cacheRequest);
    void BuildUpdatedCache();
    [return: MarshalAs(UnmanagedType.Struct)]
    object? GetCurrentPropertyValue(int propertyId);
    void GetCurrentPropertyValueEx();
    [return: MarshalAs(UnmanagedType.Struct)]
    object? GetCachedPropertyValue(int propertyId);
}

[ComImport]
[Guid("352ffba8-0973-437c-a61f-f64cafd81df9")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationCondition;

[ComImport]
[Guid("b32a92b5-bc25-4078-9c08-d7ee95c48e03")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationCacheRequest
{
    void AddProperty(int propertyId);
    void AddPattern();
    void Clone();
    void GetTreeScope();
    void SetTreeScope();
    void GetTreeFilter();
    void SetTreeFilter();
    void GetAutomationElementMode();
    void SetAutomationElementMode(int mode);
}

[ComImport]
[Guid("14314595-b4bc-4055-95f2-58f2e42c9855")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationElementArray
{
    int GetLength();
    IUIAutomationElement GetElement(int index);
}

[ComImport]
[Guid("4042c624-389c-4afc-a630-9df854a541fc")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationTreeWalker
{
    IUIAutomationElement? GetParentElement(IUIAutomationElement element);
    IUIAutomationElement? GetFirstChildElement(IUIAutomationElement element);
    void GetLastChildElement();
    IUIAutomationElement? GetNextSiblingElement(IUIAutomationElement element);
}
