#include "Memory.h"

namespace
{
    constexpr DWORD ReadableProtection =
        PAGE_READONLY | PAGE_READWRITE | PAGE_WRITECOPY | PAGE_EXECUTE_READ | PAGE_EXECUTE_READWRITE | PAGE_EXECUTE_WRITECOPY;

    // The last region looked up, as most reads are near the one before.
    thread_local uintptr_t g_regionStart = 0;
    thread_local uintptr_t g_regionEnd = 0;

    bool RegionReadable(uintptr_t address, uintptr_t& end)
    {
        if (address >= g_regionStart && address < g_regionEnd)
        {
            end = g_regionEnd;
            return true;
        }

        MEMORY_BASIC_INFORMATION info{};
        if (VirtualQuery(reinterpret_cast<const void*>(address), &info, sizeof info) != sizeof info) return false;
        if (info.State != MEM_COMMIT) return false;
        if ((info.Protect & ReadableProtection) == 0 || (info.Protect & (PAGE_GUARD | PAGE_NOACCESS)) != 0) return false;

        g_regionStart = reinterpret_cast<uintptr_t>(info.BaseAddress);
        g_regionEnd = g_regionStart + info.RegionSize;
        end = g_regionEnd;
        return true;
    }
}

namespace Memory
{
    bool Readable(const void* address, size_t size)
    {
        auto start = reinterpret_cast<uintptr_t>(address);
        if (start < 0x10000 || size == 0 || start + size < start) return false;

        uintptr_t at = start;
        while (at < start + size)
        {
            uintptr_t end = 0;
            if (!RegionReadable(at, end)) return false;
            at = end;
        }
        return true;
    }

    bool ReadPointer(const void* address, size_t offset, uintptr_t& value)
    {
        const auto* at = static_cast<const BYTE*>(address) + offset;
        if ((reinterpret_cast<uintptr_t>(at) & (sizeof(uintptr_t) - 1)) != 0) return false;
        if (!Readable(at, sizeof(uintptr_t))) return false;
        value = *reinterpret_cast<const uintptr_t*>(at);
        return true;
    }

    bool ReadDpa(uintptr_t pointer, int maxCount, Dpa& dpa)
    {
        // struct DPA { int cp; void** pp; HANDLE hheap; int cpAlloc; int cGrow; }
        const auto* raw = reinterpret_cast<const BYTE*>(pointer);
        if (!Readable(raw, 2 * sizeof(uintptr_t) + sizeof(HANDLE) + 2 * sizeof(int))) return false;

        int count = *reinterpret_cast<const int*>(raw);
        auto** items = *reinterpret_cast<void** const*>(raw + sizeof(uintptr_t));
        int allocated = *reinterpret_cast<const int*>(raw + 3 * sizeof(uintptr_t));
        if (count < 1 || count > maxCount || allocated < count || allocated > 4096) return false;
        if (!Readable(items, count * sizeof(void*))) return false;
        for (int i = 0; i < count; i++)
            if (!Readable(items[i], sizeof(uintptr_t))) return false;

        dpa.count = count;
        dpa.items = items;
        return true;
    }
}
