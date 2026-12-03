#include <windows.h>
#include <appmodel.h>
#include <shobjidl.h>
#include <shlwapi.h>
#include <wrl/client.h>
#include <atomic>
#include <new>
#include <string>
#include <vector>

using Microsoft::WRL::ComPtr;

namespace
{
    const GUID commandId = { 0x952cb21f, 0x1289, 0x43f8, { 0x8c, 0xab, 0x99, 0x7d, 0xd5, 0xa2, 0xe7, 0x18 } };
    std::atomic<long> objects{ 0 };
    std::atomic<long> locks{ 0 };
    HMODULE module = nullptr;

    HRESULT AppId(std::wstring& result)
    {
        UINT32 length = 0;
        LONG status = GetCurrentPackageFamilyName(&length, nullptr);
        if (status != ERROR_INSUFFICIENT_BUFFER)
        {
            return HRESULT_FROM_WIN32(status);
        }
        std::wstring family(length, L'\0');
        status = GetCurrentPackageFamilyName(&length, family.data());
        if (status != ERROR_SUCCESS)
        {
            return HRESULT_FROM_WIN32(status);
        }
        family.resize(length - 1);
        result = family + L"!App";
        return S_OK;
    }

    std::wstring Quote(const wchar_t* path)
    {
        std::wstring quoted = L"\"";
        size_t slashes = 0;
        for (const wchar_t* character = path; *character; ++character)
        {
            if (*character == L'\\')
            {
                ++slashes;
            }
            else
            {
                quoted.append(*character == L'"' ? 2 * slashes + 1 : slashes, L'\\');
                quoted += *character;
                slashes = 0;
            }
        }
        quoted.append(2 * slashes, L'\\');
        quoted += L'"';
        return quoted;
    }

    class Command final : public IExplorerCommand
    {
        std::atomic<ULONG> references{ 1 };
    public:
        Command() { ++objects; }
        ~Command() { --objects; }
        IFACEMETHODIMP QueryInterface(REFIID iid, void** value) override
        {
            if (!value) return E_POINTER;
            *value = nullptr;
            if (iid == IID_IUnknown || iid == IID_IExplorerCommand)
            {
                *value = static_cast<IExplorerCommand*>(this);
                AddRef();
                return S_OK;
            }
            return E_NOINTERFACE;
        }
        IFACEMETHODIMP_(ULONG) AddRef() override { return ++references; }
        IFACEMETHODIMP_(ULONG) Release() override
        {
            ULONG remaining = --references;
            if (!remaining) delete this;
            return remaining;
        }
        IFACEMETHODIMP GetTitle(IShellItemArray*, LPWSTR* title) override
        {
            return SHStrDupW(L"Optimize with Image Trimmer", title);
        }
        IFACEMETHODIMP GetIcon(IShellItemArray*, LPWSTR* icon) override
        {
            if (!icon) return E_POINTER;
            *icon = nullptr;
            wchar_t path[32768];
            DWORD length = GetModuleFileNameW(module, path, ARRAYSIZE(path));
            if (!length) return HRESULT_FROM_WIN32(GetLastError());
            if (length >= ARRAYSIZE(path) - 5) return HRESULT_FROM_WIN32(ERROR_INSUFFICIENT_BUFFER);
            wcscpy_s(path + length, ARRAYSIZE(path) - length, L",-101");
            return SHStrDupW(path, icon);
        }
        IFACEMETHODIMP GetToolTip(IShellItemArray*, LPWSTR* tooltip) override
        {
            if (!tooltip) return E_POINTER;
            *tooltip = nullptr;
            return E_NOTIMPL;
        }
        IFACEMETHODIMP GetCanonicalName(GUID* name) override
        {
            if (!name) return E_POINTER;
            *name = commandId;
            return S_OK;
        }
        IFACEMETHODIMP GetState(IShellItemArray* items, BOOL, EXPCMDSTATE* state) override
        {
            if (!state) return E_POINTER;
            DWORD count = 0;
            HRESULT hr = items ? items->GetCount(&count) : E_INVALIDARG;
            *state = SUCCEEDED(hr) && count ? ECS_ENABLED : ECS_HIDDEN;
            return S_OK;
        }
        IFACEMETHODIMP Invoke(IShellItemArray* items, IBindCtx*) override
        {
            if (!items) return E_INVALIDARG;
            try
            {
                DWORD count = 0;
                HRESULT hr = items->GetCount(&count);
                if (FAILED(hr)) return hr;
                if (!count) return E_INVALIDARG;
                std::vector<std::wstring> batches;
                std::wstring batch;
                constexpr size_t maxArguments = 30000;
                for (DWORD i = 0; i < count; ++i)
                {
                    ComPtr<IShellItem> item;
                    hr = items->GetItemAt(i, &item);
                    if (FAILED(hr)) return hr;
                    PWSTR path = nullptr;
                    hr = item->GetDisplayName(SIGDN_FILESYSPATH, &path);
                    if (FAILED(hr)) return hr;
                    std::wstring argument;
                    try { argument = Quote(path); }
                    catch (const std::bad_alloc&) { CoTaskMemFree(path); throw; }
                    CoTaskMemFree(path);
                    if (argument.size() > maxArguments) return HRESULT_FROM_WIN32(ERROR_FILENAME_EXCED_RANGE);
                    if (!batch.empty() && batch.size() + 1 + argument.size() > maxArguments)
                    {
                        batches.push_back(std::move(batch));
                        batch.clear();
                    }
                    if (!batch.empty()) batch += L' ';
                    batch += argument;
                }
                batches.push_back(std::move(batch));
                std::wstring appId;
                hr = AppId(appId);
                if (FAILED(hr)) return hr;
                ComPtr<IApplicationActivationManager> manager;
                hr = CoCreateInstance(CLSID_ApplicationActivationManager, nullptr, CLSCTX_LOCAL_SERVER, IID_PPV_ARGS(&manager));
                if (FAILED(hr)) return hr;
                for (const std::wstring& arguments : batches)
                {
                    DWORD processId = 0;
                    hr = manager->ActivateApplication(appId.c_str(), arguments.c_str(), AO_NONE, &processId);
                    if (FAILED(hr)) return hr;
                }
                return S_OK;
            }
            catch (const std::bad_alloc&)
            {
                return E_OUTOFMEMORY;
            }
        }
        IFACEMETHODIMP GetFlags(EXPCMDFLAGS* flags) override
        {
            if (!flags) return E_POINTER;
            *flags = ECF_DEFAULT;
            return S_OK;
        }
        IFACEMETHODIMP EnumSubCommands(IEnumExplorerCommand** commands) override
        {
            if (!commands) return E_POINTER;
            *commands = nullptr;
            return E_NOTIMPL;
        }
    };

    class Factory final : public IClassFactory
    {
        std::atomic<ULONG> references{ 1 };
    public:
        Factory() { ++objects; }
        ~Factory() { --objects; }
        IFACEMETHODIMP QueryInterface(REFIID iid, void** value) override
        {
            if (!value) return E_POINTER;
            *value = nullptr;
            if (iid == IID_IUnknown || iid == IID_IClassFactory)
            {
                *value = static_cast<IClassFactory*>(this);
                AddRef();
                return S_OK;
            }
            return E_NOINTERFACE;
        }
        IFACEMETHODIMP_(ULONG) AddRef() override { return ++references; }
        IFACEMETHODIMP_(ULONG) Release() override
        {
            ULONG remaining = --references;
            if (!remaining) delete this;
            return remaining;
        }
        IFACEMETHODIMP CreateInstance(IUnknown* outer, REFIID iid, void** value) override
        {
            if (!value) return E_POINTER;
            *value = nullptr;
            if (outer) return CLASS_E_NOAGGREGATION;
            Command* command = new (std::nothrow) Command();
            if (!command) return E_OUTOFMEMORY;
            HRESULT hr = command->QueryInterface(iid, value);
            command->Release();
            return hr;
        }
        IFACEMETHODIMP LockServer(BOOL lock) override
        {
            if (lock) ++locks; else --locks;
            return S_OK;
        }
    };
}

BOOL WINAPI DllMain(HINSTANCE instance, DWORD reason, LPVOID)
{
    if (reason == DLL_PROCESS_ATTACH)
    {
        module = instance;
    }
    return TRUE;
}

STDAPI DllGetClassObject(REFCLSID clsid, REFIID iid, void** value)
{
    if (!value) return E_POINTER;
    *value = nullptr;
    if (clsid != commandId) return CLASS_E_CLASSNOTAVAILABLE;
    Factory* factory = new (std::nothrow) Factory();
    if (!factory) return E_OUTOFMEMORY;
    HRESULT hr = factory->QueryInterface(iid, value);
    factory->Release();
    return hr;
}

STDAPI DllCanUnloadNow()
{
    return objects == 0 && locks == 0 ? S_OK : S_FALSE;
}
