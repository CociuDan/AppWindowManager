#include "TaskbarLists.h"
#include <dwmapi.h>
#include "Memory.h"

#include <cstdarg>
#include <cstdio>
#include <vector>

namespace
{
    // How far into each kind of object to look for the next pointer. Generous: a wrong offset only costs time, as each
    // candidate has to lead all the way to the window for it to count.
    constexpr size_t TaskListSpan = 0x800;
    constexpr size_t GroupSpan = 0x200;
    constexpr size_t ButtonSpan = 0x100;
    constexpr size_t TaskItemSpan = 0x200;
    constexpr size_t TaskGroupSpan = 0x100;
    constexpr size_t ThumbnailWindowSpan = 0x800;
    constexpr size_t ThumbnailSpan = 0x100;
    constexpr int MaxGroups = 256;
    constexpr int MaxButtons = 128;

    // Where a window turned up: the offsets followed, and its group's list of buttons.
    struct Path
    {
        size_t groupsOffset = 0;   // in the task list object: its list of groups
        size_t buttonsOffset = 0;  // in a group: its list of buttons
        size_t taskItemOffset = 0; // in a button: its task item
        size_t windowOffset = 0;   // in a task item: the window's handle
        int groupIndex = -1;
        int buttonIndex = -1;
        uintptr_t group = 0;
        Memory::Dpa buttons{};
    };

    class Text
    {
    public:
        void Line(const wchar_t* format, ...)
        {
            wchar_t buffer[512];
            va_list args;
            va_start(args, format);
            _vsnwprintf_s(buffer, _TRUNCATE, format, args);
            va_end(args);
            _text += buffer;
            _text += L"\n";
        }

        std::wstring Take() { return std::move(_text); }

    private:
        std::wstring _text;
    };

    bool TaskItemOf(uintptr_t button, size_t offset, uintptr_t& taskItem)
    {
        return Memory::ReadPointer(reinterpret_cast<void*>(button), offset, taskItem) && Memory::Readable(reinterpret_cast<void*>(taskItem), sizeof(uintptr_t));
    }

    HWND WindowOf(uintptr_t taskItem, size_t offset)
    {
        uintptr_t value = 0;
        if (!Memory::ReadPointer(reinterpret_cast<void*>(taskItem), offset, value)) return nullptr;
        HWND hwnd = reinterpret_cast<HWND>(value);
        return value != 0 && IsWindow(hwnd) ? hwnd : nullptr;
    }

    // Every way from the task list object to the window: list of groups, a group's list of buttons, a button's task
    // item, the handle in it.
    std::vector<Path> FindPaths(uintptr_t taskListObject, HWND window, size_t maxPaths)
    {
        std::vector<Path> found;
        auto wanted = reinterpret_cast<uintptr_t>(window);

        for (size_t a = 0; a < TaskListSpan && found.size() < maxPaths; a += sizeof(uintptr_t))
        {
            uintptr_t groupsPointer = 0;
            Memory::Dpa groups{};
            if (!Memory::ReadPointer(reinterpret_cast<void*>(taskListObject), a, groupsPointer)) continue;
            if (!Memory::ReadDpa(groupsPointer, MaxGroups, groups)) continue;

            for (int g = 0; g < groups.count && found.size() < maxPaths; g++)
            {
                auto group = reinterpret_cast<uintptr_t>(groups.items[g]);
                for (size_t b = 0; b < GroupSpan && found.size() < maxPaths; b += sizeof(uintptr_t))
                {
                    uintptr_t buttonsPointer = 0;
                    Memory::Dpa buttons{};
                    if (!Memory::ReadPointer(reinterpret_cast<void*>(group), b, buttonsPointer)) continue;
                    if (!Memory::ReadDpa(buttonsPointer, MaxButtons, buttons)) continue;

                    for (int i = 0; i < buttons.count && found.size() < maxPaths; i++)
                    {
                        auto button = reinterpret_cast<uintptr_t>(buttons.items[i]);
                        for (size_t c = 0; c < ButtonSpan && found.size() < maxPaths; c += sizeof(uintptr_t))
                        {
                            uintptr_t taskItem = 0;
                            if (!TaskItemOf(button, c, taskItem)) continue;
                            for (size_t d = 0; d < TaskItemSpan; d += sizeof(uintptr_t))
                            {
                                uintptr_t value = 0;
                                if (!Memory::ReadPointer(reinterpret_cast<void*>(taskItem), d, value) || value != wanted) continue;
                                found.push_back({ a, b, c, d, g, i, group, buttons });
                                break;
                            }
                        }
                    }
                }
            }
        }
        return found;
    }

    // The group's task items, by its buttons, in their order.
    std::vector<uintptr_t> TaskItems(const Path& path)
    {
        std::vector<uintptr_t> items;
        for (int i = 0; i < path.buttons.count; i++)
        {
            uintptr_t taskItem = 0;
            items.push_back(TaskItemOf(reinterpret_cast<uintptr_t>(path.buttons.items[i]), path.taskItemOffset, taskItem) ? taskItem : 0);
        }
        return items;
    }

    int IndexOf(const std::vector<uintptr_t>& items, uintptr_t item)
    {
        for (size_t i = 0; i < items.size(); i++)
            if (items[i] == item) return static_cast<int>(i);
        return -1;
    }

    // A list, at some offset in the object, holding exactly the group's task items (directly, or each in an object at
    // some offset of it), in any order. Reports each one found, with the windows in its order.
    void FindListsOfTaskItems(Text& text, const wchar_t* name, uintptr_t object, size_t span, size_t itemSpan,
        bool direct, const std::vector<uintptr_t>& taskItems, size_t windowOffset)
    {
        int reported = 0;
        for (size_t e = 0; e < span && reported < 4; e += sizeof(uintptr_t))
        {
            uintptr_t listPointer = 0;
            Memory::Dpa list{};
            if (!Memory::ReadPointer(reinterpret_cast<void*>(object), e, listPointer)) continue;
            if (!Memory::ReadDpa(listPointer, MaxButtons, list) || list.count != static_cast<int>(taskItems.size())) continue;

            for (size_t f = 0; f < (direct ? sizeof(uintptr_t) : itemSpan); f += sizeof(uintptr_t))
            {
                std::wstring windows;
                bool all = true;
                for (int i = 0; i < list.count && all; i++)
                {
                    uintptr_t taskItem = reinterpret_cast<uintptr_t>(list.items[i]);
                    if (!direct && !Memory::ReadPointer(list.items[i], f, taskItem)) all = false;
                    if (IndexOf(taskItems, taskItem) < 0) all = false;
                    else
                    {
                        wchar_t one[32];
                        swprintf_s(one, L"%s%llX", i ? L"," : L"", static_cast<unsigned long long>(reinterpret_cast<uintptr_t>(WindowOf(taskItem, windowOffset))));
                        windows += one;
                    }
                }
                if (!all) continue;
                if (direct) text.Line(L"%s=+0x%zX windows=%s", name, e, windows.c_str());
                else text.Line(L"%s=+0x%zX item.taskItem=+0x%zX windows=%s", name, e, f, windows.c_str());
                reported++;

                // Each item's first bytes, as 32-bit values, to see what an item holds besides its task item.
                for (int i = 0; !direct && i < list.count; i++)
                {
                    if (!Memory::Readable(list.items[i], 0xE0)) continue;
                    std::wstring dump;
                    const auto* words = static_cast<const DWORD*>(list.items[i]);
                    for (int w = 0; w < 0xE0 / 4; w++)
                    {
                        wchar_t one[16];
                        swprintf_s(one, L"%s%X", w ? L" " : L"", words[w]);
                        dump += one;
                    }
                    text.Line(L"%s[%d]=%s", name, i, dump.c_str());

                    // Which pointer-sized fields are DWM thumbnail handles: asking for the size of the window behind
                    // one only works for a handle this process registered.
                    const auto* fields = static_cast<const uintptr_t*>(list.items[i]);
                    for (int q = 0; q < 0xE0 / 8; q++)
                    {
                        SIZE size{};
                        if (fields[q] != 0 && SUCCEEDED(DwmQueryThumbnailSourceSize(reinterpret_cast<HTHUMBNAIL>(fields[q]), &size)))
                            text.Line(L"%s[%d].thumbnail=+0x%X size=%dx%d", name, i, q * 8, size.cx, size.cy);
                    }
                }
            }
        }
        if (reported == 0) text.Line(L"%s=none", name);
    }

    uintptr_t ObjectOf(HWND hwnd, const wchar_t*& where)
    {
        uintptr_t value = static_cast<uintptr_t>(GetWindowLongPtrW(hwnd, 0));
        where = L"extra0";
        if (value != 0 && Memory::Readable(reinterpret_cast<void*>(value), sizeof(uintptr_t))) return value;
        value = static_cast<uintptr_t>(GetWindowLongPtrW(hwnd, GWLP_USERDATA));
        where = L"userdata";
        if (value != 0 && Memory::Readable(reinterpret_cast<void*>(value), sizeof(uintptr_t))) return value;
        where = L"none";
        return 0;
    }
}

namespace TaskbarLists
{
    std::wstring Describe(HWND taskList, HWND window)
    {
        Text text;
        text.Line(L"window=%llX", static_cast<unsigned long long>(reinterpret_cast<uintptr_t>(window)));

        const wchar_t* where = nullptr;
        uintptr_t taskListObject = ObjectOf(taskList, where);
        text.Line(L"taskList.object=%s", where);
        if (taskListObject == 0) return text.Take();

        std::vector<Path> paths = FindPaths(taskListObject, window, 8);
        text.Line(L"paths=%zu", paths.size());
        for (const Path& path : paths)
        {
            text.Line(L"path=taskList+0x%zX[%d] group+0x%zX[%d] button+0x%zX taskItem+0x%zX",
                path.groupsOffset, path.groupIndex, path.buttonsOffset, path.buttonIndex, path.taskItemOffset, path.windowOffset);

            // Whether the buttons point back to this group: the group they really belong to does.
            auto firstButton = reinterpret_cast<uintptr_t>(path.buttons.items[0]);
            for (size_t o = 0; o < ButtonSpan; o += sizeof(uintptr_t))
            {
                uintptr_t value = 0;
                if (Memory::ReadPointer(reinterpret_cast<void*>(firstButton), o, value) && value == path.group)
                    text.Line(L"button.group=+0x%zX", o);
            }

            std::vector<uintptr_t> taskItems = TaskItems(path);
            std::wstring buttons;
            for (size_t i = 0; i < taskItems.size(); i++)
            {
                wchar_t one[32];
                swprintf_s(one, L"%s%llX", i ? L"," : L"", static_cast<unsigned long long>(reinterpret_cast<uintptr_t>(WindowOf(taskItems[i], path.windowOffset))));
                buttons += one;
            }
            text.Line(L"buttons=%s", buttons.c_str());

            // The group's task group: an object it points to, holding a list of the same task items.
            int taskGroups = 0;
            for (size_t e = 0; e < GroupSpan && taskGroups < 4; e += sizeof(uintptr_t))
            {
                uintptr_t taskGroup = 0;
                if (!Memory::ReadPointer(reinterpret_cast<void*>(path.group), e, taskGroup)) continue;
                if (!Memory::Readable(reinterpret_cast<void*>(taskGroup), TaskGroupSpan)) continue;
                for (size_t f = 0; f < TaskGroupSpan; f += sizeof(uintptr_t))
                {
                    uintptr_t listPointer = 0;
                    Memory::Dpa list{};
                    if (!Memory::ReadPointer(reinterpret_cast<void*>(taskGroup), f, listPointer)) continue;
                    if (!Memory::ReadDpa(listPointer, MaxButtons, list) || list.count != static_cast<int>(taskItems.size())) continue;
                    bool same = true;
                    std::wstring windows;
                    for (int i = 0; i < list.count && same; i++)
                    {
                        auto item = reinterpret_cast<uintptr_t>(list.items[i]);
                        if (IndexOf(taskItems, item) < 0) same = false;
                        wchar_t one[32];
                        swprintf_s(one, L"%s%llX", i ? L"," : L"", static_cast<unsigned long long>(reinterpret_cast<uintptr_t>(WindowOf(item, path.windowOffset))));
                        windows += one;
                    }
                    if (!same || listPointer == reinterpret_cast<uintptr_t>(nullptr)) continue;
                    text.Line(L"taskGroup=group+0x%zX items=+0x%zX windows=%s", e, f, windows.c_str());
                    taskGroups++;
                }
            }
            if (taskGroups == 0) text.Line(L"taskGroup=none");

            // The thumbnail preview, when it's open: its object's list of thumbnails, each with its task item.
            HWND preview = FindWindowExW(nullptr, nullptr, L"TaskListThumbnailWnd", nullptr);
            DWORD previewThread = preview ? GetWindowThreadProcessId(preview, nullptr) : 0;
            text.Line(L"preview=%llX visible=%d sameThread=%d", static_cast<unsigned long long>(reinterpret_cast<uintptr_t>(preview)),
                preview && IsWindowVisible(preview) ? 1 : 0, previewThread == GetCurrentThreadId() ? 1 : 0);
            if (preview)
            {
                uintptr_t previewObject = ObjectOf(preview, where);
                text.Line(L"preview.object=%s", where);
                if (previewObject != 0)
                {
                    FindListsOfTaskItems(text, L"thumbnails", previewObject, ThumbnailWindowSpan, ThumbnailSpan, false, taskItems, path.windowOffset);
                    for (size_t a = 0; a < TaskListSpan; a += sizeof(uintptr_t))
                    {
                        uintptr_t value = 0;
                        if (Memory::ReadPointer(reinterpret_cast<void*>(taskListObject), a, value) && value == previewObject)
                            text.Line(L"taskList.preview=+0x%zX", a);
                    }
                }
            }
        }
        return text.Take();
    }
}

// ---- Moving a window within its group ----------------------------------------------------------------------------

namespace
{
    constexpr size_t ThumbnailItemSpan = 0xC0; // how much of a thumbnail to look at for its slot's fields
    constexpr size_t Direct = SIZE_MAX;        // a list of task items themselves, not of objects pointing to them
    constexpr ULONGLONG SlideTime = 180;        // how long thumbnails take to slide to their new places, in ms

    // A list, in an object, holding the group's task items (directly, or each entry pointing to one).
    struct ItemList
    {
        Memory::Dpa dpa{};
        size_t offset = 0;                 // in the object: the pointer to the list
        size_t taskItemOffset = Direct;
        bool found = false;
    };

    uintptr_t TaskItemOfEntry(void* entry, size_t taskItemOffset)
    {
        if (taskItemOffset == Direct) return reinterpret_cast<uintptr_t>(entry);
        uintptr_t taskItem = 0;
        return Memory::ReadPointer(entry, taskItemOffset, taskItem) ? taskItem : 0;
    }

    // Whether each entry of the list is one of the task items, each once.
    bool HoldsExactly(const Memory::Dpa& dpa, size_t taskItemOffset, const std::vector<uintptr_t>& taskItems)
    {
        if (dpa.count != static_cast<int>(taskItems.size())) return false;
        std::vector<bool> seen(taskItems.size());
        for (int i = 0; i < dpa.count; i++)
        {
            int at = IndexOf(taskItems, TaskItemOfEntry(dpa.items[i], taskItemOffset));
            if (at < 0 || seen[at]) return false;
            seen[at] = true;
        }
        return true;
    }

    ItemList FindItemList(uintptr_t object, size_t span, bool direct, const std::vector<uintptr_t>& taskItems)
    {
        for (size_t e = 0; e < span; e += sizeof(uintptr_t))
        {
            uintptr_t pointer = 0;
            Memory::Dpa dpa{};
            if (!Memory::ReadPointer(reinterpret_cast<void*>(object), e, pointer)) continue;
            if (!Memory::ReadDpa(pointer, MaxButtons, dpa) || dpa.count != static_cast<int>(taskItems.size())) continue;
            if (direct)
            {
                if (HoldsExactly(dpa, Direct, taskItems)) return { dpa, e, Direct, true };
                continue;
            }
            for (size_t f = 0; f < ThumbnailSpan; f += sizeof(uintptr_t))
                if (HoldsExactly(dpa, f, taskItems)) return { dpa, e, f, true };
        }
        return {};
    }

    // The group's task group's list of task items: in an object the group points to.
    ItemList FindTaskGroupItems(uintptr_t group, const std::vector<uintptr_t>& taskItems)
    {
        for (size_t e = 0; e < GroupSpan; e += sizeof(uintptr_t))
        {
            uintptr_t taskGroup = 0;
            if (!Memory::ReadPointer(reinterpret_cast<void*>(group), e, taskGroup)) continue;
            if (!Memory::Readable(reinterpret_cast<void*>(taskGroup), TaskGroupSpan)) continue;
            ItemList list = FindItemList(taskGroup, TaskGroupSpan, true, taskItems);
            if (list.found) return list;
        }
        return {};
    }

    // The window's group, as found by following pointers: its buttons' task items, in order, and its task group's list.
    struct Group
    {
        Path path;
        std::vector<uintptr_t> taskItems;
        ItemList taskGroup;
    };

    // Of the ways that lead to the window, the one through its group's own list of buttons: where every button leads to
    // a window, the group's task group holds the same windows, and, should more than one way still do, nearest the start
    // of the objects. Other ways can lead to it by chance, such as through another group's objects.
    bool FindGroup(HWND taskList, HWND window, Group& found, const wchar_t*& problem)
    {
        const wchar_t* where = nullptr;
        uintptr_t taskListObject = ObjectOf(taskList, where);
        if (taskListObject == 0)
        {
            problem = L"task list unreadable";
            return false;
        }
        std::vector<Path> paths = FindPaths(taskListObject, window, 8);
        if (paths.empty())
        {
            problem = L"window not found";
            return false;
        }

        bool any = false;
        problem = L"task group not found";
        for (const Path& path : paths)
        {
            std::vector<uintptr_t> taskItems = TaskItems(path);
            bool whole = true;
            for (uintptr_t item : taskItems) whole = whole && item != 0 && WindowOf(item, path.windowOffset) != nullptr;
            if (!whole) continue;
            ItemList taskGroup = FindTaskGroupItems(path.group, taskItems);
            if (!taskGroup.found) continue;
            bool better = !any || path.buttonsOffset < found.path.buttonsOffset
                || (path.buttonsOffset == found.path.buttonsOffset && path.taskItemOffset < found.path.taskItemOffset);
            if (better) found = { path, taskItems, taskGroup };
            any = true;
        }
        return any;
    }

    std::wstring OrderText(const Group& group)
    {
        std::wstring text = L"order=";
        wchar_t one[24];
        for (size_t i = 0; i < group.taskItems.size(); i++)
        {
            swprintf_s(one, L"%s%llX", i ? L"," : L"",
                static_cast<unsigned long long>(reinterpret_cast<uintptr_t>(WindowOf(group.taskItems[i], group.path.windowOffset))));
            text += one;
        }
        return text;
    }

    // Puts the list's entries in the order of their task items in `order`.
    void Reorder(const ItemList& list, const std::vector<uintptr_t>& order)
    {
        std::vector<void*> entries(order.size());
        for (int i = 0; i < list.dpa.count; i++)
            entries[IndexOf(order, TaskItemOfEntry(list.dpa.items[i], list.taskItemOffset))] = list.dpa.items[i];
        for (size_t i = 0; i < entries.size(); i++) list.dpa.items[i] = entries[i];
    }

    struct Field
    {
        size_t offset;
        size_t size;
    };

    const BYTE* At(const void* entry, size_t offset) { return static_cast<const BYTE*>(entry) + offset; }
    int IntAt(const void* entry, size_t offset) { return *reinterpret_cast<const int*>(At(entry, offset)); }
    RECT RectAt(const void* entry, size_t offset) { return *reinterpret_cast<const RECT*>(At(entry, offset)); }

    // The fields that say where a thumbnail is in the preview: its index (0, 1, 2...) and the rectangles it's drawn in,
    // the whole thumbnail with its title and, inside it, the window's live image.
    struct Layout
    {
        std::vector<Field> fields;
        size_t whole = Direct;
        size_t image = Direct;

        bool Found() const { return whole != Direct && image != Direct; }
    };

    // Whether the field is a rectangle in every thumbnail, stepping along the preview from one thumbnail to the next:
    // across when it's wider than tall, else down. They needn't be the same size: a window's thumbnail is as wide as
    // the window's shape makes it, so a narrow window's is narrower, and a low window's image is lower.
    bool IsPlace(const Memory::Dpa& thumbnails, size_t offset, bool across)
    {
        for (int i = 0; i < thumbnails.count; i++)
        {
            RECT r = RectAt(thumbnails.items[i], offset);
            if (r.left < 0 || r.top < 0 || r.right <= r.left || r.bottom <= r.top || r.right >= 0x8000 || r.bottom >= 0x8000) return false;
            if (i == 0) continue;
            RECT p = RectAt(thumbnails.items[i - 1], offset);
            if (across ? r.left < p.right : r.top < p.bottom) return false;
        }
        return true;
    }

    // Whether the rectangle has the same place across the preview in every thumbnail, and is big enough to be one.
    bool IsWhole(const Memory::Dpa& thumbnails, size_t offset, bool across)
    {
        RECT first = RectAt(thumbnails.items[0], offset);
        for (int i = 0; i < thumbnails.count; i++)
        {
            RECT r = RectAt(thumbnails.items[i], offset);
            if (r.right - r.left < 16 || r.bottom - r.top < 16) return false;
            if (across ? r.top != first.top || r.bottom != first.bottom : r.left != first.left || r.right != first.right) return false;
        }
        return true;
    }

    // Whether the one rectangle is inside the other in every thumbnail.
    bool IsInside(const Memory::Dpa& thumbnails, size_t inner, size_t outer)
    {
        for (int i = 0; i < thumbnails.count; i++)
        {
            RECT in = RectAt(thumbnails.items[i], inner), out = RectAt(thumbnails.items[i], outer);
            if (in.left < out.left || in.top < out.top || in.right > out.right || in.bottom > out.bottom) return false;
        }
        return true;
    }

    long long Area(const Memory::Dpa& thumbnails, size_t offset)
    {
        long long area = 0;
        for (int i = 0; i < thumbnails.count; i++)
        {
            RECT r = RectAt(thumbnails.items[i], offset);
            area += static_cast<long long>(r.right - r.left) * (r.bottom - r.top);
        }
        return area;
    }

    Layout FindLayout(const Memory::Dpa& thumbnails, bool across)
    {
        Layout layout;
        if (thumbnails.count < 2) return layout;
        for (int i = 0; i < thumbnails.count; i++)
            if (!Memory::Readable(thumbnails.items[i], ThumbnailItemSpan)) return layout;

        std::vector<size_t> rects;
        for (size_t o = 0; o + sizeof(int) <= ThumbnailItemSpan; o += sizeof(int))
        {
            bool index = true;
            for (int i = 0; i < thumbnails.count && index; i++) index = IntAt(thumbnails.items[i], o) == i;
            if (index)
                layout.fields.push_back({ o, sizeof(int) });
            else if (o + sizeof(RECT) <= ThumbnailItemSpan && IsPlace(thumbnails, o, across))
            {
                rects.push_back(o);
                o += sizeof(RECT) - sizeof(int);
            }
        }

        for (size_t o : rects)
            if (IsWhole(thumbnails, o, across) && (layout.whole == Direct || Area(thumbnails, o) > Area(thumbnails, layout.whole))) layout.whole = o;
        if (layout.whole == Direct) return layout;
        for (size_t o : rects)
        {
            if (!IsInside(thumbnails, o, layout.whole)) continue;
            layout.fields.push_back({ o, sizeof(RECT) });
            if (o != layout.whole && (layout.image == Direct || Area(thumbnails, o) < Area(thumbnails, layout.image))) layout.image = o;
        }
        return layout;
    }

    // Whether the preview's thumbnails go across, rather than down: the way the window holding them is longer.
    bool GoesAcross(HWND overlay)
    {
        RECT bounds{};
        return !overlay || !GetWindowRect(overlay, &bounds) || bounds.right - bounds.left >= bounds.bottom - bounds.top;
    }
    // Where a thumbnail keeps its DWM thumbnail handle: the field every thumbnail has a live one of its own in. Handles
    // are small numbers, so another field can hold one by chance, as one that's 255 in every thumbnail did; but then
    // they all hold the same.
    size_t DwmThumbnailOffset(const Memory::Dpa& thumbnails)
    {
        for (size_t o = 0; o < ThumbnailItemSpan; o += sizeof(uintptr_t))
        {
            bool all = true;
            std::vector<uintptr_t> seen;
            for (int i = 0; i < thumbnails.count && all; i++)
            {
                uintptr_t value = 0;
                SIZE size{};
                all = Memory::ReadPointer(thumbnails.items[i], o, value) && value != 0 && IndexOf(seen, value) < 0
                    && SUCCEEDED(DwmQueryThumbnailSourceSize(reinterpret_cast<HTHUMBNAIL>(value), &size));
                seen.push_back(value);
            }
            if (all) return o;
        }
        return Direct;
    }

    // What each thumbnail holds, for the log when its fields aren't recognised: its numbers, and which of its fields
    // are DWM thumbnail handles.
    std::wstring ThumbnailsText(const Memory::Dpa& thumbnails)
    {
        std::wstring text;
        wchar_t one[48];
        for (int i = 0; i < thumbnails.count; i++)
        {
            swprintf_s(one, L"thumbnail%d=", i);
            text += one;
            if (!Memory::Readable(thumbnails.items[i], ThumbnailItemSpan))
            {
                text += L"unreadable\n";
                continue;
            }
            for (size_t o = 0; o < ThumbnailItemSpan; o += sizeof(uintptr_t))
            {
                uintptr_t value = 0;
                SIZE size{};
                int low = IntAt(thumbnails.items[i], o), high = IntAt(thumbnails.items[i], o + sizeof(int));
                if (Memory::ReadPointer(thumbnails.items[i], o, value) && value != 0
                    && SUCCEEDED(DwmQueryThumbnailSourceSize(reinterpret_cast<HTHUMBNAIL>(value), &size)))
                    swprintf_s(one, L" +%zX:dwm(%ldx%ld)", o, size.cx, size.cy);
                else if (low >= -0x8000 && low < 0x8000 && high >= -0x8000 && high < 0x8000)
                    swprintf_s(one, L" +%zX:%d,%d", o, low, high);
                else
                    swprintf_s(one, L" +%zX:other", o);
                text += one;
            }
            text += L"\n";
        }
        return text;
    }

    // The thumbnails sliding to their places: each is drawn `from` away from its place, less and less until it's there.
    // Its place is what its fields hold once it's there (`places`); while it slides they're moved along with it.
    struct Slide
    {
        bool active = false;
        HWND preview = nullptr;
        uintptr_t previewObject = 0;
        size_t listOffset = 0;
        std::vector<void*> items;               // the thumbnails, in their new order
        std::vector<Field> fields;
        std::vector<std::vector<BYTE>> places;  // each thumbnail's fields, as they are once it's there
        std::vector<POINT> from;
        size_t image = 0;                       // the field with the rectangle the window's live image is drawn in
        size_t dwm = 0;                         // the thumbnail's DWM thumbnail handle
        POINT shift{};                          // from the thumbnails' window to the preview's, which DWM goes by
        ULONGLONG start = 0;
        UINT_PTR timer = 0;
    };

    Slide g_slide;

    // The window holding the preview's thumbnails: owned by it, or, as Explorer sometimes stops owning it while it's
    // still shown (after a drag), a visible one inside it.
    HWND OverlayOf(HWND preview)
    {
        RECT bounds{};
        GetWindowRect(preview, &bounds);
        HWND inside = nullptr;
        HWND overlay = nullptr;
        while ((overlay = FindWindowExW(nullptr, overlay, L"TaskListOverlayWnd", nullptr)) != nullptr)
        {
            if (!IsWindowVisible(overlay)) continue;
            if (GetWindow(overlay, GW_OWNER) == preview) return overlay;
            RECT r{}, common{};
            GetWindowRect(overlay, &r);
            if (!inside && IntersectRect(&common, &r, &bounds) && EqualRect(&common, &r)) inside = overlay;
        }
        return inside;
    }

    // Whether the thumbnails sliding are still the preview's, in that order: the preview may have closed, freeing them.
    bool SlideStillThere()
    {
        if (!IsWindow(g_slide.preview) || !IsWindowVisible(g_slide.preview)) return false;
        uintptr_t pointer = 0;
        Memory::Dpa dpa{};
        if (!Memory::ReadPointer(reinterpret_cast<void*>(g_slide.previewObject), g_slide.listOffset, pointer)) return false;
        if (!Memory::ReadDpa(pointer, MaxButtons, dpa) || dpa.count != static_cast<int>(g_slide.items.size())) return false;
        for (int i = 0; i < dpa.count; i++)
            if (dpa.items[i] != g_slide.items[i]) return false;
        return true;
    }

    // Draws each thumbnail `share` of its `from` away from its place: 1 where it slides from, 0 there.
    void DrawSlide(double share, bool redraw = true)
    {
        for (size_t i = 0; i < g_slide.items.size(); i++)
        {
            auto* entry = static_cast<BYTE*>(g_slide.items[i]);
            LONG dx = static_cast<LONG>(g_slide.from[i].x * share), dy = static_cast<LONG>(g_slide.from[i].y * share);
            size_t read = 0;
            for (const Field& field : g_slide.fields)
            {
                memcpy(entry + field.offset, g_slide.places[i].data() + read, field.size);
                if (field.size == sizeof(RECT)) OffsetRect(reinterpret_cast<RECT*>(entry + field.offset), dx, dy);
                read += field.size;
            }

            if (!redraw) continue;
            DWM_THUMBNAIL_PROPERTIES properties{};
            properties.dwFlags = DWM_TNP_RECTDESTINATION;
            properties.rcDestination = RectAt(entry, g_slide.image);
            OffsetRect(&properties.rcDestination, g_slide.shift.x, g_slide.shift.y);
            DwmUpdateThumbnailProperties(*reinterpret_cast<HTHUMBNAIL*>(entry + g_slide.dwm), &properties);
        }
        if (!redraw) return;
        InvalidateRect(g_slide.preview, nullptr, TRUE);
        if (HWND overlay = OverlayOf(g_slide.preview)) InvalidateRect(overlay, nullptr, TRUE);
    }

    void StopSlide()
    {
        if (g_slide.timer) KillTimer(nullptr, g_slide.timer);
        g_slide.timer = 0;
        g_slide.active = false;
    }

    // How far along the slide is, eased so it slows down as it arrives: 0 at the start, 1 done.
    double SlideProgress()
    {
        double t = static_cast<double>(GetTickCount64() - g_slide.start) / SlideTime;
        if (t >= 1) return 1;
        double left = 1 - t;
        return 1 - left * left * left;
    }

    void CALLBACK SlideTick(HWND, UINT, UINT_PTR, DWORD)
    {
        if (!g_slide.active || !SlideStillThere())
        {
            StopSlide();
            return;
        }
        double progress = SlideProgress();
        DrawSlide(1 - progress);
        if (progress >= 1) StopSlide();
    }

    // Moves the open preview's thumbnails into the order, each keeping its own size with the same gaps between them, and
    // slides them there from where they're drawn now. Returns what it did, for the reply.
    std::wstring ReorderThumbnails(HWND preview, const std::vector<uintptr_t>& taskItems, const std::vector<uintptr_t>& order)
    {
        if (!preview || !IsWindowVisible(preview)) return L"thumbnails=closed";
        const wchar_t* where = nullptr;
        uintptr_t previewObject = ObjectOf(preview, where);
        if (previewObject == 0) return L"thumbnails=unreadable";
        ItemList thumbnails = FindItemList(previewObject, ThumbnailWindowSpan, false, taskItems);
        if (!thumbnails.found) return L"thumbnails=other group";
        const int count = thumbnails.dpa.count;

        // Where each is drawn now, should they be sliding: then their fields are first put back as they are once there.
        std::vector<POINT> drawnAway(count);
        if (g_slide.active && g_slide.preview == preview && SlideStillThere())
        {
            double share = 1 - SlideProgress();
            for (size_t i = 0; i < g_slide.items.size(); i++)
                drawnAway[i] = { static_cast<LONG>(g_slide.from[i].x * share), static_cast<LONG>(g_slide.from[i].y * share) };
            DrawSlide(0);
        }
        else drawnAway.assign(count, POINT{});
        StopSlide();

        // The rectangles are measured from the window holding the thumbnails (TaskListOverlayWnd); DWM measures from the
        // preview's, so where it is in the preview is kept too.
        HWND overlay = OverlayOf(preview);
        bool across = GoesAcross(overlay);
        POINT shift{};
        if (overlay)
        {
            RECT bounds{};
            GetWindowRect(overlay, &bounds);
            shift = { bounds.left, bounds.top };
            ScreenToClient(preview, &shift);
        }

        Layout layout = FindLayout(thumbnails.dpa, across);
        if (!layout.Found()) return L"thumbnails=layout not recognised (places)\n" + ThumbnailsText(thumbnails.dpa);
        size_t dwm = DwmThumbnailOffset(thumbnails.dpa);
        if (dwm == Direct) return L"thumbnails=layout not recognised (images)\n" + ThumbnailsText(thumbnails.dpa);

        // Where the thumbnails are, and the gaps between them, before they change places.
        std::vector<void*> before(thumbnails.dpa.items, thumbnails.dpa.items + count);
        std::vector<RECT> old(count);
        for (int i = 0; i < count; i++) old[i] = RectAt(before[i], layout.whole);
        Reorder(thumbnails, order);

        g_slide.preview = preview;
        g_slide.previewObject = previewObject;
        g_slide.listOffset = thumbnails.offset;
        g_slide.items.assign(thumbnails.dpa.items, thumbnails.dpa.items + count);
        g_slide.fields = layout.fields;
        g_slide.places.assign(count, {});
        g_slide.image = layout.image;
        g_slide.dwm = dwm;
        g_slide.shift = shift;
        g_slide.from.assign(count, POINT{});
        bool moving = false;
        LONG at = across ? old[0].left : old[0].top;
        for (int i = 0; i < count; i++)
        {
            int was = 0;
            while (before[was] != g_slide.items[i]) was++;
            LONG dx = across ? at - old[was].left : 0, dy = across ? 0 : at - old[was].top;

            // Its fields once it's there: its rectangles moved along, and its new index.
            for (const Field& field : layout.fields)
            {
                RECT r{};
                if (field.size == sizeof(RECT))
                {
                    r = RectAt(g_slide.items[i], field.offset);
                    OffsetRect(&r, dx, dy);
                }
                const BYTE* value = field.size == sizeof(RECT) ? reinterpret_cast<const BYTE*>(&r) : reinterpret_cast<const BYTE*>(&i);
                g_slide.places[i].insert(g_slide.places[i].end(), value, value + field.size);
            }
            g_slide.from[i] = { drawnAway[was].x - dx, drawnAway[was].y - dy };
            moving = moving || g_slide.from[i].x != 0 || g_slide.from[i].y != 0;

            at += across ? old[was].right - old[was].left : old[was].bottom - old[was].top;
            if (i + 1 < count) at += across ? old[i + 1].left - old[i].right : old[i + 1].top - old[i].bottom;
        }
        g_slide.active = true;
        DrawSlide(1);
        if (moving)
        {
            g_slide.start = GetTickCount64();
            g_slide.timer = SetTimer(nullptr, 0, 10, SlideTick);
        }
        if (!g_slide.timer)
        {
            DrawSlide(0);
            g_slide.active = false;
        }

        wchar_t text[128];
        swprintf_s(text, L"thumbnails=moved fields=%zu image=+0x%zX dwm=+0x%zX", layout.fields.size(), layout.image, dwm);
        return text;
    }
}

namespace TaskbarLists
{
    std::wstring Move(HWND taskList, HWND window, HWND before)
    {
        Group group;
        const wchar_t* problem = nullptr;
        if (!FindGroup(taskList, window, group, problem)) return std::wstring(L"error=") + problem;
        std::vector<uintptr_t>& taskItems = group.taskItems;
        uintptr_t moving = taskItems[group.path.buttonIndex];

        // The new order: the window taken out and put before `before` (or last).
        std::vector<uintptr_t> order;
        for (uintptr_t item : taskItems)
            if (item != moving) order.push_back(item);
        auto at = order.end();
        if (before)
            for (auto it = order.begin(); it != order.end(); ++it)
                if (WindowOf(*it, group.path.windowOffset) == before) at = it;
        order.insert(at, moving);
        if (order == taskItems) return L"result=unchanged\n" + OrderText(group);

        ItemList buttons{ group.path.buttons, 0, group.path.taskItemOffset, true };
        Reorder(group.taskGroup, order);
        Reorder(buttons, order);
        InvalidateRect(taskList, nullptr, FALSE);

        HWND preview = FindWindowExW(nullptr, nullptr, L"TaskListThumbnailWnd", nullptr);
        std::wstring thumbnails = ReorderThumbnails(preview, taskItems, order);
        group.taskItems = order;
        return L"result=moved\n" + thumbnails + L"\n" + OrderText(group);
    }

    std::wstring Order(HWND taskList, HWND window)
    {
        Group group;
        const wchar_t* problem = nullptr;
        if (!FindGroup(taskList, window, group, problem)) return std::wstring(L"error=") + problem;
        return OrderText(group);
    }

    std::wstring Preview(HWND taskList, HWND anyWindow)
    {
        Group hint;
        const wchar_t* problem = nullptr;
        if (!FindGroup(taskList, anyWindow, hint, problem)) return std::wstring(L"error=") + problem;

        HWND preview = FindWindowExW(nullptr, nullptr, L"TaskListThumbnailWnd", nullptr);
        if (!preview || !IsWindowVisible(preview)) return L"preview=closed";
        const wchar_t* where = nullptr;
        uintptr_t previewObject = ObjectOf(preview, where);
        if (previewObject == 0) return L"error=preview unreadable";

        // A list in the preview's object whose entries each lead to a different window, through a task item at the same
        // offset; it counts once those task items are exactly the first window's group's, so a list that leads to
        // windows by chance doesn't.
        for (size_t e = 0; e < ThumbnailWindowSpan; e += sizeof(uintptr_t))
        {
            uintptr_t pointer = 0;
            Memory::Dpa dpa{};
            if (!Memory::ReadPointer(reinterpret_cast<void*>(previewObject), e, pointer)) continue;
            if (!Memory::ReadDpa(pointer, MaxButtons, dpa) || dpa.count < 2) continue;

            for (size_t f = 0; f < ThumbnailSpan; f += sizeof(uintptr_t))
            {
                std::vector<HWND> windows;
                for (int i = 0; i < dpa.count; i++)
                {
                    uintptr_t taskItem = 0;
                    if (!Memory::ReadPointer(dpa.items[i], f, taskItem)) break;
                    HWND window = WindowOf(taskItem, hint.path.windowOffset);
                    if (!window) break;
                    bool again = false;
                    for (HWND seen : windows) again = again || seen == window;
                    if (again) break;
                    windows.push_back(window);
                }
                if (windows.size() != static_cast<size_t>(dpa.count)) continue;

                Group group;
                if (!FindGroup(taskList, windows[0], group, problem) || !HoldsExactly(dpa, f, group.taskItems)) continue;

                std::wstring text = L"preview=";
                wchar_t one[24];
                for (size_t i = 0; i < windows.size(); i++)
                {
                    swprintf_s(one, L"%s%llX", i ? L"," : L"", static_cast<unsigned long long>(reinterpret_cast<uintptr_t>(windows[i])));
                    text += one;
                }
                // Where each is, as they aren't all the same size.
                Layout layout = FindLayout(dpa, GoesAcross(OverlayOf(preview)));
                if (!layout.Found()) return text;
                text += L"\nplaces=";
                wchar_t place[64];
                for (int i = 0; i < dpa.count; i++)
                {
                    RECT r = RectAt(dpa.items[i], layout.whole);
                    swprintf_s(place, L"%s%ld,%ld,%ld,%ld", i ? L";" : L"", r.left, r.top, r.right, r.bottom);
                    text += place;
                }
                return text;
            }
        }
        return L"preview=unknown";
    }

    void StopAnimations()
    {
        // Run as the DLL is unloaded, so only puts the fields back: the preview's windows are left as they are.
        if (g_slide.active && SlideStillThere()) DrawSlide(0, false);
        StopSlide();
    }
}
