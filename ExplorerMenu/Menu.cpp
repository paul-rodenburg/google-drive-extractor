#define UNICODE
#include <windows.h>
#include <shobjidl.h>
#include <shlwapi.h>
#include <wrl.h>
#include <wrl/module.h>
#include <string>

using namespace Microsoft::WRL;
extern "C" IMAGE_DOS_HEADER __ImageBase;

class __declspec(uuid("34820132-82B6-4504-B353-5AB55D4BA1F7")) DriveCommand final
    : public RuntimeClass<RuntimeClassFlags<ClassicCom>, IExplorerCommand>
{
    static std::wstring App()
    {
        wchar_t module[32768];
        DWORD size = GetModuleFileNameW(reinterpret_cast<HMODULE>(&__ImageBase), module, ARRAYSIZE(module));
        if (!size || size >= ARRAYSIZE(module)) return {};
        std::wstring path(module, size);
        return path.substr(0, path.rfind(L'\\') + 1) + L"DriveExtractor.exe";
    }
public:
    IFACEMETHODIMP GetTitle(IShellItemArray*, LPWSTR* text) override { return SHStrDupW(L"Merge with Google Drive Extractor", text); }
    IFACEMETHODIMP GetIcon(IShellItemArray*, LPWSTR* icon) override { return SHStrDupW((App() + L",0").c_str(), icon); }
    IFACEMETHODIMP GetToolTip(IShellItemArray*, LPWSTR* tip) override { *tip = nullptr; return E_NOTIMPL; }
    IFACEMETHODIMP GetCanonicalName(GUID* id) override { *id = __uuidof(DriveCommand); return S_OK; }
    IFACEMETHODIMP GetState(IShellItemArray*, BOOL, EXPCMDSTATE* state) override { *state = ECS_ENABLED; return S_OK; }
    IFACEMETHODIMP GetFlags(EXPCMDFLAGS* flags) override { *flags = ECF_DEFAULT; return S_OK; }
    IFACEMETHODIMP EnumSubCommands(IEnumExplorerCommand** result) override { *result = nullptr; return E_NOTIMPL; }
    IFACEMETHODIMP Invoke(IShellItemArray* items, IBindCtx*) override
    {
        DWORD count = 0;
        if (!items || FAILED(items->GetCount(&count)) || count == 0) return E_INVALIDARG;
        auto exe = App();
        if (exe.empty()) return E_FAIL;
        std::wstring command = L"\"" + exe + L"\" --explorer";
        for (DWORD i = 0; i < count; ++i)
        {
            ComPtr<IShellItem> item;
            LPWSTR name = nullptr;
            if (FAILED(items->GetItemAt(i, &item)) || FAILED(item->GetDisplayName(SIGDN_FILESYSPATH, &name))) return E_FAIL;
            std::wstring path(name);
            CoTaskMemFree(name);
            if (path.find(L'"') != std::wstring::npos || _wcsicmp(PathFindExtensionW(path.c_str()),L".zip")) return E_INVALIDARG;
            command += L" \"" + path + L"\"";
        }
        STARTUPINFOW info{ sizeof(info) };
        PROCESS_INFORMATION process{};
        if (!CreateProcessW(exe.c_str(),command.data(),nullptr,nullptr,FALSE,0,nullptr,nullptr,&info,&process))
            return HRESULT_FROM_WIN32(GetLastError());
        CloseHandle(process.hThread);
        CloseHandle(process.hProcess);
        return S_OK;
    }
};
CoCreatableClass(DriveCommand);
#pragma comment(linker, "/EXPORT:DllGetClassObject,PRIVATE")
#pragma comment(linker, "/EXPORT:DllCanUnloadNow,PRIVATE")
STDAPI DllGetClassObject(REFCLSID id, REFIID iid, void** result)
{ return Module<InProc>::GetModule().GetClassObject(id,iid,result); }
STDAPI DllCanUnloadNow()
{ return Module<InProc>::GetModule().Terminate() ? S_OK : S_FALSE; }
