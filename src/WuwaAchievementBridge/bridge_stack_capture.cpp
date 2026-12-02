// Freestanding x64 Windows DLL: no CRT and no Windows SDK headers/import libs.
// The loader resolves the small Win32 surface from already loaded modules.

typedef unsigned char BYTE;
typedef unsigned short WORD;
typedef unsigned long DWORD;
typedef unsigned long long QWORD;
typedef unsigned long long SIZE_T;
typedef long long SSIZE_T;
typedef void* PVOID;
typedef PVOID HANDLE;
typedef PVOID HMODULE;
typedef PVOID HWND;
typedef PVOID HHOOK;
typedef long long LPARAM;
typedef unsigned long long WPARAM;
typedef long long LRESULT;
typedef int BOOL;

#define WINAPI __stdcall
#define TRUE_VALUE 1
#define FALSE_VALUE 0
#define DLL_PROCESS_ATTACH 1
#define MEM_COMMIT 0x1000
#define MEM_PRIVATE 0x20000
#define PAGE_NOACCESS 0x01
#define PAGE_READWRITE 0x04
#define PAGE_WRITECOPY 0x08
#define PAGE_EXECUTE_READWRITE 0x40
#define PAGE_EXECUTE_WRITECOPY 0x80
#define PAGE_GUARD 0x100
#define GENERIC_WRITE 0x40000000
#define OPEN_EXISTING 3
#define FILE_ATTRIBUTE_NORMAL 0x80
#define INVALID_HANDLE_VALUE ((HANDLE)(SSIZE_T)-1)

extern "C" unsigned __int64 __readgsqword(unsigned long Offset);
extern "C" long _InterlockedCompareExchange(long volatile* Destination, long Exchange, long Comparand);
#pragma intrinsic(__readgsqword)
#pragma intrinsic(_InterlockedCompareExchange)

struct LIST_ENTRY64
{
    QWORD Flink;
    QWORD Blink;
};

struct UNICODE_STRING64
{
    WORD Length;
    WORD MaximumLength;
    DWORD Padding;
    QWORD Buffer;
};

struct MEMORY_BASIC_INFORMATION64
{
    QWORD BaseAddress;
    QWORD AllocationBase;
    DWORD AllocationProtect;
    WORD PartitionId;
    WORD Padding;
    QWORD RegionSize;
    DWORD State;
    DWORD Protect;
    DWORD Type;
    DWORD Padding2;
};

typedef SIZE_T(WINAPI* VirtualQueryFn)(PVOID, MEMORY_BASIC_INFORMATION64*, SIZE_T);
typedef HANDLE(WINAPI* CreateThreadFn)(PVOID, SIZE_T, DWORD(WINAPI*)(PVOID), PVOID, DWORD, DWORD*);
typedef HANDLE(WINAPI* CreateFileWFn)(const wchar_t*, DWORD, DWORD, PVOID, DWORD, DWORD, HANDLE);
typedef BOOL(WINAPI* WriteFileFn)(HANDLE, const void*, DWORD, DWORD*, PVOID);
typedef BOOL(WINAPI* CloseHandleFn)(HANDLE);
typedef DWORD(WINAPI* GetCurrentProcessIdFn)();
typedef QWORD(WINAPI* GetTickCount64Fn)();
typedef void(WINAPI* SleepFn)(DWORD);
typedef BOOL(WINAPI* WaitNamedPipeWFn)(const wchar_t*, DWORD);
typedef LRESULT(WINAPI* CallNextHookExFn)(HHOOK, int, WPARAM, LPARAM);
typedef int(__cdecl* CSpecificHandlerFn)(PVOID, PVOID, PVOID, PVOID);

static VirtualQueryFn gVirtualQuery;
static CreateThreadFn gCreateThread;
static CreateFileWFn gCreateFileW;
static WriteFileFn gWriteFile;
static CloseHandleFn gCloseHandle;
static GetCurrentProcessIdFn gGetCurrentProcessId;
static GetTickCount64Fn gGetTickCount64;
static SleepFn gSleep;
static WaitNamedPipeWFn gWaitNamedPipeW;
static CallNextHookExFn gCallNextHookEx;
static CSpecificHandlerFn gCSpecificHandler;
static volatile long gStarted;
static volatile QWORD gWindowStackBase;
static volatile QWORD gWindowStackLimit;

extern "C" int __cdecl __C_specific_handler(PVOID record, PVOID frame, PVOID context, PVOID dispatcher)
{
    return gCSpecificHandler ? gCSpecificHandler(record, frame, context, dispatcher) : 0;
}

static char LowerAscii(char value)
{
    return (value >= 'A' && value <= 'Z') ? (char)(value + ('a' - 'A')) : value;
}

static wchar_t LowerWide(wchar_t value)
{
    return (value >= L'A' && value <= L'Z') ? (wchar_t)(value + (L'a' - L'A')) : value;
}

static BOOL EqualAscii(const char* left, const char* right)
{
    while (*left && *right)
    {
        if (LowerAscii(*left++) != LowerAscii(*right++))
        {
            return FALSE_VALUE;
        }
    }
    return *left == *right;
}

static BOOL EqualModuleName(const UNICODE_STRING64* name, const wchar_t* expected)
{
    if (!name || !name->Buffer)
    {
        return FALSE_VALUE;
    }
    const wchar_t* actual = (const wchar_t*)name->Buffer;
    SIZE_T actualChars = name->Length / sizeof(wchar_t);
    SIZE_T expectedChars = 0;
    while (expected[expectedChars])
    {
        expectedChars++;
    }
    if (actualChars != expectedChars)
    {
        return FALSE_VALUE;
    }
    for (SIZE_T index = 0; index < actualChars; index++)
    {
        if (LowerWide(actual[index]) != LowerWide(expected[index]))
        {
            return FALSE_VALUE;
        }
    }
    return TRUE_VALUE;
}

static PVOID FindLoadedModule(const wchar_t* moduleName)
{
    BYTE* peb = (BYTE*)__readgsqword(0x60);
    if (!peb)
    {
        return 0;
    }
    BYTE* ldr = *(BYTE**)(peb + 0x18);
    if (!ldr)
    {
        return 0;
    }
    LIST_ENTRY64* head = (LIST_ENTRY64*)(ldr + 0x20);
    LIST_ENTRY64* current = (LIST_ENTRY64*)head->Flink;
    while (current && current != head)
    {
        BYTE* entry = (BYTE*)current - 0x10;
        UNICODE_STRING64* baseName = (UNICODE_STRING64*)(entry + 0x58);
        if (EqualModuleName(baseName, moduleName))
        {
            return *(PVOID*)(entry + 0x30);
        }
        current = (LIST_ENTRY64*)current->Flink;
    }
    return 0;
}

static PVOID ResolveExport(PVOID module, const char* exportName)
{
    if (!module)
    {
        return 0;
    }
    BYTE* base = (BYTE*)module;
    DWORD peOffset = *(DWORD*)(base + 0x3C);
    BYTE* nt = base + peOffset;
    DWORD exportRva = *(DWORD*)(nt + 0x88);
    DWORD exportSize = *(DWORD*)(nt + 0x8C);
    if (!exportRva)
    {
        return 0;
    }
    BYTE* directory = base + exportRva;
    DWORD numberOfNames = *(DWORD*)(directory + 24);
    DWORD* functions = (DWORD*)(base + *(DWORD*)(directory + 28));
    DWORD* names = (DWORD*)(base + *(DWORD*)(directory + 32));
    WORD* ordinals = (WORD*)(base + *(DWORD*)(directory + 36));
    for (DWORD index = 0; index < numberOfNames; index++)
    {
        const char* name = (const char*)(base + names[index]);
        if (!EqualAscii(name, exportName))
        {
            continue;
        }
        DWORD functionRva = functions[ordinals[index]];
        if (functionRva >= exportRva && functionRva < exportRva + exportSize)
        {
            // Kernel32 forwarding is avoided by resolving its implementation from KernelBase.
            return 0;
        }
        return base + functionRva;
    }
    return 0;
}

static BOOL ResolveApis()
{
    PVOID kernelBase = FindLoadedModule(L"kernelbase.dll");
    PVOID kernel32 = FindLoadedModule(L"kernel32.dll");
    PVOID user32 = FindLoadedModule(L"user32.dll");
    PVOID ntdll = FindLoadedModule(L"ntdll.dll");
#define RESOLVE_KERNEL(field, type, name) \
    field = (type)ResolveExport(kernelBase, name); \
    if (!field) field = (type)ResolveExport(kernel32, name)
    RESOLVE_KERNEL(gVirtualQuery, VirtualQueryFn, "VirtualQuery");
    RESOLVE_KERNEL(gCreateThread, CreateThreadFn, "CreateThread");
    RESOLVE_KERNEL(gCreateFileW, CreateFileWFn, "CreateFileW");
    RESOLVE_KERNEL(gWriteFile, WriteFileFn, "WriteFile");
    RESOLVE_KERNEL(gCloseHandle, CloseHandleFn, "CloseHandle");
    RESOLVE_KERNEL(gGetCurrentProcessId, GetCurrentProcessIdFn, "GetCurrentProcessId");
    RESOLVE_KERNEL(gGetTickCount64, GetTickCount64Fn, "GetTickCount64");
    RESOLVE_KERNEL(gSleep, SleepFn, "Sleep");
    RESOLVE_KERNEL(gWaitNamedPipeW, WaitNamedPipeWFn, "WaitNamedPipeW");
#undef RESOLVE_KERNEL
    gCallNextHookEx = (CallNextHookExFn)ResolveExport(user32, "CallNextHookEx");
    gCSpecificHandler = (CSpecificHandlerFn)ResolveExport(ntdll, "__C_specific_handler");
    return gVirtualQuery && gCreateThread && gCreateFileW && gWriteFile && gCloseHandle &&
        gGetCurrentProcessId && gGetTickCount64 && gSleep && gWaitNamedPipeW && gCSpecificHandler;
}

static void AppendWide(wchar_t* target, SIZE_T* length, const wchar_t* value)
{
    while (*value)
    {
        target[(*length)++] = *value++;
    }
}

static void AppendDecimal(wchar_t* target, SIZE_T* length, DWORD value)
{
    wchar_t reverse[16];
    SIZE_T count = 0;
    do
    {
        reverse[count++] = (wchar_t)(L'0' + (value % 10));
        value /= 10;
    } while (value);
    while (count)
    {
        target[(*length)++] = reverse[--count];
    }
}

static BOOL WriteAll(HANDLE pipe, const void* data, SIZE_T length)
{
    const BYTE* cursor = (const BYTE*)data;
    while (length)
    {
        DWORD requested = length > 0x400000 ? 0x400000 : (DWORD)length;
        DWORD written = 0;
        if (!gWriteFile(pipe, cursor, requested, &written, 0) || written == 0)
        {
            return FALSE_VALUE;
        }
        cursor += written;
        length -= written;
    }
    return TRUE_VALUE;
}

static SIZE_T TextLength(const char* text)
{
    SIZE_T length = 0;
    while (text[length])
    {
        length++;
    }
    return length;
}

static BOOL WriteText(HANDLE pipe, BYTE kind, const char* text)
{
    DWORD length = (DWORD)TextLength(text);
    return WriteAll(pipe, &kind, 1) && WriteAll(pipe, &length, 4) && WriteAll(pipe, text, length);
}

static BOOL ReadVarint(const BYTE* end, const BYTE** position, QWORD* value)
{
    QWORD result = 0;
    int shift = 0;
    while (*position < end && shift < 64)
    {
        BYTE current = *(*position)++;
        result |= ((QWORD)(current & 0x7F)) << shift;
        if ((current & 0x80) == 0)
        {
            *value = result;
            return TRUE_VALUE;
        }
        shift += 7;
    }
    return FALSE_VALUE;
}

static BOOL ValidateScalar(const BYTE* begin, const BYTE* end, DWORD maximumField, BOOL requireId)
{
    BOOL hasId = FALSE_VALUE;
    const BYTE* position = begin;
    while (position < end)
    {
        QWORD key = 0;
        QWORD value = 0;
        if (!ReadVarint(end, &position, &key) || (key & 7) != 0 || (key >> 3) == 0 ||
            (key >> 3) > maximumField || !ReadVarint(end, &position, &value))
        {
            return FALSE_VALUE;
        }
        DWORD field = (DWORD)(key >> 3);
        if (field == 1)
        {
            if (hasId || (requireId && (value == 0 || value > 0x7FFFFFFF)))
            {
                return FALSE_VALUE;
            }
            hasId = TRUE_VALUE;
        }
        else if (field == 3 && value > 1)
        {
            return FALSE_VALUE;
        }
    }
    return !requireId || hasId;
}

static BOOL ValidateAchievementEntry(const BYTE* begin, const BYTE* end)
{
    BOOL hasId = FALSE_VALUE;
    const BYTE* position = begin;
    while (position < end)
    {
        QWORD key = 0;
        if (!ReadVarint(end, &position, &key))
        {
            return FALSE_VALUE;
        }
        DWORD field = (DWORD)(key >> 3);
        DWORD wire = (DWORD)(key & 7);
        if (field >= 1 && field <= 3 && wire == 0)
        {
            QWORD value = 0;
            if (!ReadVarint(end, &position, &value))
            {
                return FALSE_VALUE;
            }
            if (field == 1)
            {
                if (hasId || value == 0 || value > 0x7FFFFFFF)
                {
                    return FALSE_VALUE;
                }
                hasId = TRUE_VALUE;
            }
            else if (field == 3 && value > 1)
            {
                return FALSE_VALUE;
            }
        }
        else if (field == 4 && wire == 2)
        {
            QWORD length = 0;
            if (!ReadVarint(end, &position, &length) || length > (QWORD)(end - position))
            {
                return FALSE_VALUE;
            }
            const BYTE* nestedEnd = position + (SIZE_T)length;
            if (!ValidateScalar(position, nestedEnd, 2, FALSE_VALUE))
            {
                return FALSE_VALUE;
            }
            position = nestedEnd;
        }
        else
        {
            return FALSE_VALUE;
        }
    }
    return hasId;
}

static BOOL ValidateGroup(const BYTE* begin, const BYTE* end, DWORD* entryCount)
{
    BOOL hasGroupEntry = FALSE_VALUE;
    DWORD entries = 0;
    const BYTE* position = begin;
    while (position < end)
    {
        QWORD key = 0;
        QWORD length = 0;
        if (!ReadVarint(end, &position, &key) || (key & 7) != 2 ||
            ((key >> 3) != 1 && (key >> 3) != 2) ||
            !ReadVarint(end, &position, &length) || length > (QWORD)(end - position))
        {
            return FALSE_VALUE;
        }
        const BYTE* nestedEnd = position + (SIZE_T)length;
        if ((key >> 3) == 1)
        {
            if (hasGroupEntry || !ValidateScalar(position, nestedEnd, 3, TRUE_VALUE))
            {
                return FALSE_VALUE;
            }
            hasGroupEntry = TRUE_VALUE;
        }
        else
        {
            if (!ValidateAchievementEntry(position, nestedEnd))
            {
                return FALSE_VALUE;
            }
            entries++;
        }
        position = nestedEnd;
    }
    *entryCount = entries;
    return hasGroupEntry && entries > 0;
}

struct Candidate
{
    const BYTE* Begin;
    DWORD Length;
    DWORD Groups;
    DWORD Entries;
    BYTE Profile;
};

static const BYTE* FindByte(const BYTE* begin, const BYTE* end, BYTE value)
{
    const QWORD ones = 0x0101010101010101ULL;
    const QWORD highBits = 0x8080808080808080ULL;
    const QWORD repeated = ones * value;
    const BYTE* position = begin;
    while ((SIZE_T)(end - position) >= sizeof(QWORD))
    {
        QWORD word = *(const QWORD*)position ^ repeated;
        if (((word - ones) & ~word & highBits) != 0)
        {
            for (int index = 0; index < 8; index++)
            {
                if (position[index] == value)
                {
                    return position + index;
                }
            }
        }
        position += sizeof(QWORD);
    }
    while (position < end)
    {
        if (*position == value)
        {
            return position;
        }
        position++;
    }
    return end;
}

static BOOL FindProfileCandidate(
    const BYTE* begin,
    const BYTE* end,
    BYTE profile,
    DWORD groupField,
    DWORD starField,
    DWORD finishField,
    Candidate* candidate)
{
    BYTE groupTag = (BYTE)((groupField << 3) | 2);
    const BYTE* search = begin;
    while (search < end)
    {
        search = FindByte(search, end, groupTag);
        if (search == end)
        {
            break;
        }
        const BYTE* start = search;
        const BYTE* position = search;
        DWORD groups = 0;
        DWORD entries = 0;
        while (position < end && *position == groupTag)
        {
            const BYTE* lengthPosition = position + 1;
            QWORD groupLength = 0;
            if (!ReadVarint(end, &lengthPosition, &groupLength) || groupLength > 1000000 ||
                groupLength > (QWORD)(end - lengthPosition))
            {
                break;
            }
            const BYTE* groupEnd = lengthPosition + (SIZE_T)groupLength;
            DWORD groupEntries = 0;
            if (!ValidateGroup(lengthPosition, groupEnd, &groupEntries))
            {
                break;
            }
            groups++;
            entries += groupEntries;
            position = groupEnd;
        }
        if (groups >= 3 && entries >= 20)
        {
            BOOL hasStar = FALSE_VALUE;
            BOOL hasFinish = FALSE_VALUE;
            for (int count = 0; count < 2 && position < end; count++)
            {
                const BYTE* trial = position;
                QWORD key = 0;
                QWORD value = 0;
                if (!ReadVarint(end, &trial, &key) || (key & 7) != 0 ||
                    (((key >> 3) != starField || hasStar) && ((key >> 3) != finishField || hasFinish)) ||
                    !ReadVarint(end, &trial, &value))
                {
                    break;
                }
                if ((key >> 3) == starField) hasStar = TRUE_VALUE;
                if ((key >> 3) == finishField) hasFinish = TRUE_VALUE;
                position = trial;
            }
            SIZE_T length = (SIZE_T)(position - start);
            if (length <= 0x04000000)
            {
                candidate->Begin = start;
                candidate->Length = (DWORD)length;
                candidate->Groups = groups;
                candidate->Entries = entries;
                candidate->Profile = profile;
                return TRUE_VALUE;
            }
        }
        search = start + 1;
    }
    return FALSE_VALUE;
}

static BOOL IsEligible(const MEMORY_BASIC_INFORMATION64* information)
{
    DWORD baseProtection = information->Protect & 0xFF;
    BOOL writable = baseProtection == PAGE_READWRITE || baseProtection == PAGE_WRITECOPY ||
        baseProtection == PAGE_EXECUTE_READWRITE || baseProtection == PAGE_EXECUTE_WRITECOPY;
    return information->State == MEM_COMMIT && information->Type == MEM_PRIVATE && writable &&
        (information->Protect & (PAGE_GUARD | PAGE_NOACCESS)) == 0;
}

static BOOL ScanCurrentProcess(Candidate* candidate)
{
    QWORD address = 0x10000;
    const QWORD maximumAddress = 0x00007FFFFFFFFFFFULL;
    while (address < maximumAddress)
    {
        MEMORY_BASIC_INFORMATION64 information;
        SIZE_T queried = gVirtualQuery((PVOID)address, &information, sizeof(information));
        if (!queried || information.RegionSize == 0)
        {
            break;
        }
        if (IsEligible(&information) && information.RegionSize <= 0x40000000ULL)
        {
            const BYTE* begin = (const BYTE*)information.BaseAddress;
            const BYTE* end = begin + information.RegionSize;
            __try
            {
                if (FindProfileCandidate(begin, end, 36, 5, 10, 13, candidate) ||
                    FindProfileCandidate(begin, end, 35, 14, 8, 11, candidate))
                {
                    return TRUE_VALUE;
                }
            }
            __except (1)
            {
                // The region changed after VirtualQuery; continue with the next one.
            }
        }
        QWORD next = information.BaseAddress + information.RegionSize;
        if (next <= address)
        {
            break;
        }
        address = next;
    }
    return FALSE_VALUE;
}

static BOOL WriteCandidate(HANDLE pipe, const Candidate* candidate)
{
    BYTE kind = 2;
    return WriteAll(pipe, &kind, 1) &&
        WriteAll(pipe, &candidate->Profile, 1) &&
        WriteAll(pipe, &candidate->Groups, 4) &&
        WriteAll(pipe, &candidate->Entries, 4) &&
        WriteAll(pipe, &candidate->Length, 4) &&
        WriteAll(pipe, candidate->Begin, candidate->Length);
}

static BOOL IsReadableRange(const BYTE* begin, QWORD length)
{
    if (!begin || length == 0 || length > 0x04000000ULL ||
        (QWORD)begin + length < (QWORD)begin)
    {
        return FALSE_VALUE;
    }
    QWORD cursor = (QWORD)begin;
    QWORD end = cursor + length;
    while (cursor < end)
    {
        MEMORY_BASIC_INFORMATION64 information;
        if (!gVirtualQuery((PVOID)cursor, &information, sizeof(information)) ||
            information.State != MEM_COMMIT ||
            (information.Protect & (PAGE_GUARD | PAGE_NOACCESS)) != 0)
        {
            return FALSE_VALUE;
        }
        QWORD next = information.BaseAddress + information.RegionSize;
        if (next <= cursor)
        {
            return FALSE_VALUE;
        }
        cursor = next;
    }
    return TRUE_VALUE;
}

// The caller supplies an exact payload range. Scalars may precede the groups
// (3.7 serializes finish=1 and stars=4 before groups=9).
static BOOL ValidateExactResponse(const BYTE* begin, const BYTE* end, BYTE profile,
    DWORD groupField, DWORD starField, DWORD finishField, Candidate* candidate)
{
    const BYTE* position = begin;
    DWORD groups = 0, entries = 0;
    BOOL hasStar = FALSE_VALUE, hasFinish = FALSE_VALUE;
    while (position < end)
    {
        QWORD key = 0, value = 0;
        if (!ReadVarint(end, &position, &key)) return FALSE_VALUE;
        DWORD field = (DWORD)(key >> 3), wire = (DWORD)(key & 7);
        if (field == groupField && wire == 2)
        {
            if (!ReadVarint(end, &position, &value) || value > (QWORD)(end - position)) return FALSE_VALUE;
            const BYTE* groupEnd = position + (SIZE_T)value;
            DWORD count = 0;
            if (!ValidateGroup(position, groupEnd, &count)) return FALSE_VALUE;
            groups++; entries += count; position = groupEnd;
        }
        else if (wire == 0 && ((field == starField && !hasStar) || (field == finishField && !hasFinish)))
        {
            if (!ReadVarint(end, &position, &value) || value > 0x7FFFFFFFULL) return FALSE_VALUE;
            if (field == starField) hasStar = TRUE_VALUE;
            else hasFinish = TRUE_VALUE;
        }
        else return FALSE_VALUE;
    }
    if (groups < 3 || entries < 20) return FALSE_VALUE;
    candidate->Begin = begin;
    candidate->Length = (DWORD)(end - begin);
    candidate->Groups = groups;
    candidate->Entries = entries;
    candidate->Profile = profile;
    return TRUE_VALUE;
}

static BOOL ScanStackForResponse(const BYTE* stackLimit, const BYTE* stackBase, Candidate* candidate)
{
    if (!stackLimit || !stackBase || stackLimit >= stackBase ||
        (QWORD)(stackBase - stackLimit) > 0x10000000ULL)
    {
        return FALSE_VALUE;
    }

    QWORD address = (QWORD)stackLimit;
    QWORD maximum = (QWORD)stackBase;
    while (address < maximum)
    {
        MEMORY_BASIC_INFORMATION64 information;
        if (!gVirtualQuery((PVOID)address, &information, sizeof(information)) || !information.RegionSize)
        {
            break;
        }
        QWORD regionBeginValue = information.BaseAddress > address ? information.BaseAddress : address;
        QWORD regionEndValue = information.BaseAddress + information.RegionSize;
        if (regionEndValue > maximum) regionEndValue = maximum;
        if (information.State == MEM_COMMIT &&
            (information.Protect & (PAGE_GUARD | PAGE_NOACCESS)) == 0 &&
            regionEndValue > regionBeginValue + 24)
        {
            const BYTE* begin = (const BYTE*)((regionBeginValue + 7) & ~7ULL);
            const BYTE* end = (const BYTE*)regionEndValue;
            __try
            {
                for (const BYTE* position = begin; position + 24 <= end; position += 8)
                {
                    WORD messageId = *(const WORD*)(position + 6);
                    if (messageId != 28221 && messageId != 26649 && messageId != 19753)
                    {
                        continue;
                    }
                    const BYTE* payload = *(const BYTE* const*)(position + 8);
                    QWORD payloadLength = *(const QWORD*)(position + 16);
                    if (payloadLength < 64 || payloadLength > 0x04000000ULL ||
                        !IsReadableRange(payload, payloadLength))
                    {
                        continue;
                    }
                    Candidate parsed = {};
                    BOOL valid = messageId == 19753
                        ? ValidateExactResponse(payload, payload + payloadLength, 38, 12, 10, 2, &parsed)
                        : messageId == 26649
                        ? ValidateExactResponse(payload, payload + payloadLength, 37, 9, 4, 1, &parsed)
                        : ValidateExactResponse(payload, payload + payloadLength, 36, 5, 10, 13, &parsed);
                    if (valid)
                    {
                        *candidate = parsed;
                        return TRUE_VALUE;
                    }
                }
            }
            __except (1)
            {
            }
        }
        QWORD next = information.BaseAddress + information.RegionSize;
        if (next <= address) break;
        address = next;
    }
    return FALSE_VALUE;
}

static DWORD WINAPI Worker(PVOID)
{
    if (!ResolveApis())
    {
        return 1;
    }
    wchar_t pipeName[96];
    SIZE_T pipeLength = 0;
    AppendWide(pipeName, &pipeLength, L"\\\\.\\pipe\\WuwaAchievementPipe-");
    AppendDecimal(pipeName, &pipeLength, gGetCurrentProcessId());
    pipeName[pipeLength] = 0;

    HANDLE pipe = INVALID_HANDLE_VALUE;
    for (DWORD attempt = 0; attempt < 300 && pipe == INVALID_HANDLE_VALUE; attempt++)
    {
        pipe = gCreateFileW(pipeName, GENERIC_WRITE, 0, 0, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, 0);
        if (pipe == INVALID_HANDLE_VALUE)
        {
            gWaitNamedPipeW(pipeName, 100);
        }
    }
    if (pipe == INVALID_HANDLE_VALUE)
    {
        return 2;
    }

    WriteText(pipe, 1, "成就响应栈捕获桥接已在目标进程中运行。");
    WriteText(pipe, 1, "正在监视游戏窗口线程的成就明文参数（3.6:28221 / 3.7:26649 / 3.8:19753）；请继续登录并进入角色。");

    QWORD deadline = gGetTickCount64() + 300000;
    while (gGetTickCount64() < deadline)
    {
        Candidate candidate = {};
        QWORD stackBase = gWindowStackBase;
        QWORD stackLimit = gWindowStackLimit;
        if (stackBase && stackLimit &&
            ScanStackForResponse((const BYTE*)stackLimit, (const BYTE*)stackBase, &candidate))
        {
            WriteCandidate(pipe, &candidate);
            BYTE done = 0xFF;
            WriteAll(pipe, &done, 1);
            gCloseHandle(pipe);
            return 0;
        }
        gSleep(1);
    }

    WriteText(pipe, 3, "等待期间没有在游戏窗口线程栈上捕获到匹配版本的完整成就明文参数。");
    BYTE done = 0xFF;
    WriteAll(pipe, &done, 1);
    gCloseHandle(pipe);
    return 3;
}

static void StartOnce()
{
    if (_InterlockedCompareExchange(&gStarted, 1, 0) != 0)
    {
        return;
    }
    if (!ResolveApis())
    {
        return;
    }
    HANDLE worker = gCreateThread(0, 0, Worker, 0, 0, 0);
    if (worker)
    {
        gCloseHandle(worker);
    }
}

extern "C" __declspec(dllexport) DWORD WINAPI WuwaAchievementBridgeMain(PVOID)
{
    StartOnce();
    return 0;
}

extern "C" __declspec(dllexport) LRESULT WINAPI WuwaAchievementWndHook(int code, WPARAM wParam, LPARAM lParam)
{
    gWindowStackBase = __readgsqword(0x08);
    gWindowStackLimit = __readgsqword(0x10);
    StartOnce();
    return gCallNextHookEx ? gCallNextHookEx(0, code, wParam, lParam) : 0;
}

extern "C" BOOL WINAPI DllMainCRTStartup(HMODULE, DWORD reason, PVOID)
{
    if (reason == DLL_PROCESS_ATTACH)
    {
        gStarted = 0;
        gWindowStackBase = 0;
        gWindowStackLimit = 0;
    }
    return TRUE_VALUE;
}
