#pragma once

#include <windows.h>
#include <cstddef>
#include <cstdint>

// Reading Explorer's memory without knowing its layout: every pointer is checked before it's followed, so a wrong
// guess reads nothing instead of crashing Explorer.
namespace Memory
{
    // Whether [address, address + size) is committed, readable memory.
    bool Readable(const void* address, size_t size);

    // Reads a pointer-sized value at address + offset, or returns false.
    bool ReadPointer(const void* address, size_t offset, uintptr_t& value);

    // Explorer keeps its lists in comctl32 DPAs: a count, then a pointer to that many item pointers.
    struct Dpa
    {
        int count;
        void** items;
    };

    // Whether the pointer is to something shaped like a DPA with 1 to maxCount readable items.
    bool ReadDpa(uintptr_t pointer, int maxCount, Dpa& dpa);
}
