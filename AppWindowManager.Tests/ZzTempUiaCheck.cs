using AppWindowManager;
using Xunit;

namespace AppWindowManager.Tests;

public class ZzTempUiaCheck
{
    [Fact]
    public void ListenersAndDesktopSearchWork()
    {
        var automation = UiAutomation.Create();
        var heard = new Heard();
        var tray = NativeMethods.FindWindow("Shell_TrayWnd", null);
        automation.AddFocusChangedEventHandler(null, heard);
        automation.AddStructureChangedEventHandler(automation.ElementFromHandle(tray), UiAutomation.ScopeSubtree, null, heard);
        automation.AddAutomationEventHandler(20016, automation.GetRootElement(), UiAutomation.ScopeSubtree, null, heard);
        var condition = automation.CreatePropertyCondition(UiAutomation.ClassNameProperty, "MSTaskListWClass");
        var found = automation.GetRootElement().FindAll(UiAutomation.ScopeDescendants, condition);
        Assert.True(found.GetLength() >= 1);
        var all = automation.ElementFromHandle(tray).FindAll(UiAutomation.ScopeDescendants, automation.CreateTrueCondition());
        Assert.True(all.GetLength() > 5);
        Assert.NotNull(automation.GetControlViewWalker().GetFirstChildElement(automation.ElementFromHandle(tray)));
        Assert.NotNull(UiAutomation.CreateWindows8().ElementFromHandle(tray));
        automation.RemoveAllEventHandlers();
    }

    private sealed class Heard : IUIAutomationEventHandler, IUIAutomationStructureChangedEventHandler, IUIAutomationFocusChangedEventHandler
    {
        public void HandleAutomationEvent(IUIAutomationElement sender, int eventId) { }
        public void HandleStructureChangedEvent(IUIAutomationElement sender, int changeType, int[]? runtimeId) { }
        public void HandleFocusChangedEvent(IUIAutomationElement sender) { }
    }
}
