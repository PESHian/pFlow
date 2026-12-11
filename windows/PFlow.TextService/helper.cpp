#ifndef UNICODE
#define UNICODE
#endif
#ifndef _UNICODE
#define _UNICODE
#endif
#define WIN32_LEAN_AND_MEAN
#include "protocol.h"
#include "embedded_dlls.h"
#include <aclapi.h>
#include <bcrypt.h>
#include <sddl.h>
#include <objbase.h>
#include <string>
#include <vector>

typedef HRESULT (STDAPICALLTYPE *DllRegFn)();

static bool Sha256Hex(const uint8_t* data, size_t len, std::wstring& hexOut) {
    BCRYPT_ALG_HANDLE alg = nullptr;
    BCRYPT_HASH_HANDLE hash = nullptr;
    bool ok = false;
    if (BCryptOpenAlgorithmProvider(&alg, BCRYPT_SHA256_ALGORITHM, nullptr, 0) == 0) {
        DWORD objLen = 0, cb = 0;
        if (BCryptGetProperty(alg, BCRYPT_OBJECT_LENGTH, (PUCHAR)&objLen, sizeof(objLen), &cb, 0) == 0 && objLen > 0) {
            std::vector<uint8_t> obj(objLen);
            if (BCryptCreateHash(alg, &hash, obj.data(), objLen, nullptr, 0, 0) == 0) {
                uint8_t digest[32] = {};
                if (BCryptHashData(hash, const_cast<PUCHAR>(data), (ULONG)len, 0) == 0
                    && BCryptFinishHash(hash, digest, sizeof(digest), 0) == 0) {
                    static const wchar_t kHex[] = L"0123456789abcdef";
                    hexOut.resize(64);
                    for (int i = 0; i < 32; i++) {
                        hexOut[i * 2] = kHex[digest[i] >> 4];
                        hexOut[i * 2 + 1] = kHex[digest[i] & 0xF];
                    }
                    ok = true;
                }
                BCryptDestroyHash(hash);
            }
        }
        BCryptCloseAlgorithmProvider(alg, 0);
    }
    return ok;
}

static bool FileSha256Hex(const std::wstring& path, std::wstring& hexOut) {
    HANDLE f = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (f == INVALID_HANDLE_VALUE) return false;
    LARGE_INTEGER sz = {};
    bool ok = false;
    if (GetFileSizeEx(f, &sz) && sz.QuadPart > 0 && sz.QuadPart <= 16 * 1024 * 1024) {
        std::vector<uint8_t> buf((size_t)sz.QuadPart);
        DWORD rd = 0;
        if (ReadFile(f, buf.data(), (DWORD)buf.size(), &rd, nullptr) && rd == buf.size()) {
            ok = Sha256Hex(buf.data(), buf.size(), hexOut);
        }
    }
    CloseHandle(f);
    return ok;
}

static bool IsSidMatchWellKnown(PSID sid, WELL_KNOWN_SID_TYPE kind) {
    BYTE buf[SECURITY_MAX_SID_SIZE];
    DWORD sz = sizeof(buf);
    if (!CreateWellKnownSid(kind, nullptr, buf, &sz)) return false;
    return EqualSid(sid, buf) != FALSE;
}

static bool IsTrustedOwnerSid(PSID owner, bool allowTrustedInstaller) {
    if (!owner) return false;
    if (IsSidMatchWellKnown(owner, WinBuiltinAdministratorsSid)) return true;
    if (IsSidMatchWellKnown(owner, WinLocalSystemSid)) return true;
    if (allowTrustedInstaller) {
        PSID ti = nullptr;
        if (ConvertStringSidToSidW(L"S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464", &ti) && ti) {
            bool m = EqualSid(owner, ti) != FALSE;
            LocalFree(ti);
            if (m) return true;
        }
    }
    return false;
}

static bool HasTrustedOwner(const std::wstring& path, bool allowTrustedInstaller) {
    PSID owner = nullptr;
    PSECURITY_DESCRIPTOR sd = nullptr;
    if (GetNamedSecurityInfoW(path.c_str(), SE_FILE_OBJECT, OWNER_SECURITY_INFORMATION, &owner, nullptr, nullptr, nullptr, &sd) != ERROR_SUCCESS)
        return false;
    bool ok = IsTrustedOwnerSid(owner, allowTrustedInstaller);
    if (sd) LocalFree(sd);
    return ok;
}

static bool IsNotReparsePoint(const std::wstring& path) {
    DWORD a = GetFileAttributesW(path.c_str());
    return a != INVALID_FILE_ATTRIBUTES && (a & FILE_ATTRIBUTE_REPARSE_POINT) == 0;
}

static bool ApplyProtectedAcl(const std::wstring& path, bool isDir) {
    BYTE adminsBuf[SECURITY_MAX_SID_SIZE], systemBuf[SECURITY_MAX_SID_SIZE], usersBuf[SECURITY_MAX_SID_SIZE];
    DWORD s1 = sizeof(adminsBuf), s2 = sizeof(systemBuf), s3 = sizeof(usersBuf);
    if (!CreateWellKnownSid(WinBuiltinAdministratorsSid, nullptr, adminsBuf, &s1)) return false;
    if (!CreateWellKnownSid(WinLocalSystemSid, nullptr, systemBuf, &s2)) return false;
    if (!CreateWellKnownSid(WinBuiltinUsersSid, nullptr, usersBuf, &s3)) return false;
    PSID appPkg = nullptr;
    if (!ConvertStringSidToSidW(L"S-1-15-2-1", &appPkg) || !appPkg) return false;

    DWORD inherit = isDir ? (CONTAINER_INHERIT_ACE | OBJECT_INHERIT_ACE) : NO_INHERITANCE;
    EXPLICIT_ACCESS_W ea[4] = {};
    ea[0].grfAccessPermissions = FILE_ALL_ACCESS;
    ea[0].grfAccessMode = SET_ACCESS;
    ea[0].grfInheritance = inherit;
    ea[0].Trustee.TrusteeForm = TRUSTEE_IS_SID;
    ea[0].Trustee.ptstrName = (LPWSTR)adminsBuf;

    ea[1].grfAccessPermissions = FILE_ALL_ACCESS;
    ea[1].grfAccessMode = SET_ACCESS;
    ea[1].grfInheritance = inherit;
    ea[1].Trustee.TrusteeForm = TRUSTEE_IS_SID;
    ea[1].Trustee.ptstrName = (LPWSTR)systemBuf;

    ea[2].grfAccessPermissions = FILE_GENERIC_READ | FILE_GENERIC_EXECUTE;
    ea[2].grfAccessMode = SET_ACCESS;
    ea[2].grfInheritance = inherit;
    ea[2].Trustee.TrusteeForm = TRUSTEE_IS_SID;
    ea[2].Trustee.ptstrName = (LPWSTR)usersBuf;

    ea[3].grfAccessPermissions = FILE_GENERIC_READ | FILE_GENERIC_EXECUTE;
    ea[3].grfAccessMode = SET_ACCESS;
    ea[3].grfInheritance = inherit;
    ea[3].Trustee.TrusteeForm = TRUSTEE_IS_SID;
    ea[3].Trustee.ptstrName = (LPWSTR)appPkg;

    PACL dacl = nullptr;
    bool ok = false;
    if (SetEntriesInAclW(4, ea, nullptr, &dacl) == ERROR_SUCCESS && dacl) {
        DWORD res = SetNamedSecurityInfoW(
            const_cast<LPWSTR>(path.c_str()),
            SE_FILE_OBJECT,
            OWNER_SECURITY_INFORMATION | DACL_SECURITY_INFORMATION | PROTECTED_DACL_SECURITY_INFORMATION,
            adminsBuf, nullptr, dacl, nullptr);
        ok = (res == ERROR_SUCCESS);
        LocalFree(dacl);
    }
    LocalFree(appPkg);
    return ok;
}

static bool ReadHklmProgramFiles(std::wstring& outPath) {
    HKEY hk = nullptr;
    if (RegOpenKeyExW(HKEY_LOCAL_MACHINE, L"SOFTWARE\\Microsoft\\Windows\\CurrentVersion", 0, KEY_READ | KEY_WOW64_64KEY, &hk) != ERROR_SUCCESS)
        return false;
    DWORD type = 0, bytes = 0;
    bool ok = false;
    if (RegQueryValueExW(hk, L"ProgramFilesDir", nullptr, &type, nullptr, &bytes) == ERROR_SUCCESS
        && (type == REG_SZ || type == REG_EXPAND_SZ) && bytes >= 6 && bytes <= 1024) {
        std::wstring buf(bytes / sizeof(wchar_t), L'\0');
        if (RegQueryValueExW(hk, L"ProgramFilesDir", nullptr, &type, reinterpret_cast<LPBYTE>(&buf[0]), &bytes) == ERROR_SUCCESS) {
            size_t nul = buf.find(L'\0');
            if (nul != std::wstring::npos) buf.resize(nul);
            while (buf.size() > 3 && (buf.back() == L'\\' || buf.back() == L'/')) buf.pop_back();
            if (buf.size() >= 4 && ((buf[0] >= L'A' && buf[0] <= L'Z') || (buf[0] >= L'a' && buf[0] <= L'z'))
                && buf[1] == L':' && buf[2] == L'\\' && buf.find(L"..") == std::wstring::npos) {
                outPath = std::move(buf);
                ok = true;
            }
        }
    }
    RegCloseKey(hk);
    return ok;
}

// Verify every directory component of ProgramFilesDir is not a reparse point and is trusted-owned.
static bool VerifyProgramFilesChain(const std::wstring& pfDir) {
    size_t pos = 3;
    while (pos <= pfDir.size()) {
        size_t next = pfDir.find(L'\\', pos);
        std::wstring part = (next == std::wstring::npos) ? pfDir : pfDir.substr(0, next);
        if (!IsNotReparsePoint(part) || !HasTrustedOwner(part, true)) return false;
        if (next == std::wstring::npos) break;
        pos = next + 1;
    }
    return true;
}

static bool DeleteTrustedTree(const std::wstring& dir, bool allowRebootQueue) {
    DWORD a = GetFileAttributesW(dir.c_str());
    if (a == INVALID_FILE_ATTRIBUTES) return true;
    if ((a & FILE_ATTRIBUTE_REPARSE_POINT) != 0) return RemoveDirectoryW(dir.c_str()) != FALSE;
    if (!HasTrustedOwner(dir, false)) return false;

    WIN32_FIND_DATAW fd = {};
    HANDLE h = FindFirstFileW((dir + L"\\*").c_str(), &fd);
    if (h != INVALID_HANDLE_VALUE) {
        do {
            if (wcscmp(fd.cFileName, L".") == 0 || wcscmp(fd.cFileName, L"..") == 0) continue;
            std::wstring child = dir + L"\\" + fd.cFileName;
            if ((fd.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0) {
                if ((fd.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0) RemoveDirectoryW(child.c_str());
                else DeleteFileW(child.c_str());
            } else if ((fd.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0) {
                DeleteTrustedTree(child, allowRebootQueue);
            } else {
                if (!DeleteFileW(child.c_str()) && allowRebootQueue) {
                    MoveFileExW(child.c_str(), nullptr, MOVEFILE_DELAY_UNTIL_REBOOT);
                }
            }
        } while (FindNextFileW(h, &fd));
        FindClose(h);
    }
    if (!RemoveDirectoryW(dir.c_str()) && allowRebootQueue) {
        MoveFileExW(dir.c_str(), nullptr, MOVEFILE_DELAY_UNTIL_REBOOT);
    }
    return true;
}

static bool EnsureTrustedAdminDir(const std::wstring& dir) {
    DWORD a = GetFileAttributesW(dir.c_str());
    if (a != INVALID_FILE_ATTRIBUTES) {
        if ((a & FILE_ATTRIBUTE_REPARSE_POINT) != 0) {
            if (!RemoveDirectoryW(dir.c_str())) return false;
        } else if (!HasTrustedOwner(dir, false)) {
            return false;
        }
    }
    if (GetFileAttributesW(dir.c_str()) == INVALID_FILE_ATTRIBUTES) {
        if (!CreateDirectoryW(dir.c_str(), nullptr) && GetLastError() != ERROR_ALREADY_EXISTS) return false;
    }
    if (!IsNotReparsePoint(dir)) return false;
    return ApplyProtectedAcl(dir, true);
}

static HRESULT InvokeDllEntry(const std::wstring& dllPath, const char* entry) {
    HMODULE mod = LoadLibraryExW(dllPath.c_str(), nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (!mod) return HRESULT_FROM_WIN32(GetLastError());
    auto fn = reinterpret_cast<DllRegFn>(GetProcAddress(mod, entry));
    HRESULT hr = fn ? fn() : HRESULT_FROM_WIN32(ERROR_PROC_NOT_FOUND);
    FreeLibrary(mod);
    return hr;
}

static bool IsUnderPrefix(const std::wstring& path, const std::wstring& root) {
    if (path.find(L"..") != std::wstring::npos) return false;
    std::wstring p = root;
    if (!p.empty() && p.back() != L'\\') p += L'\\';
    return path.size() > p.size() && _wcsnicmp(path.c_str(), p.c_str(), p.size()) == 0;
}

static int DoRegister() {
    std::wstring pfDir;
    if (!ReadHklmProgramFiles(pfDir) || !VerifyProgramFilesChain(pfDir)) return 10;

#if defined(__aarch64__)
    const uint8_t* bytes = kPFlowDllArm64; size_t len = kPFlowDllArm64Len; const wchar_t* expectedSha = kPFlowShaArm64;
#elif defined(__x86_64__)
    const uint8_t* bytes = kPFlowDllX64; size_t len = kPFlowDllX64Len; const wchar_t* expectedSha = kPFlowShaX64;
#else
    const uint8_t* bytes = kPFlowDllX86; size_t len = kPFlowDllX86Len; const wchar_t* expectedSha = kPFlowShaX86;
#endif

    std::wstring memSha;
    if (!Sha256Hex(bytes, len, memSha) || _wcsicmp(memSha.c_str(), expectedSha) != 0) return 11;

    std::wstring appRoot = pfDir + L"\\pFlow";
    std::wstring tsRoot = appRoot + L"\\TextService";
    std::wstring verDir = tsRoot + L"\\" + memSha.substr(0, 12);
    std::wstring targetDll = verDir + L"\\pFlowTextService.dll";

    if (!EnsureTrustedAdminDir(appRoot)) return 12;
    if (!EnsureTrustedAdminDir(tsRoot)) return 13;
    if (!EnsureTrustedAdminDir(verDir)) return 14;

    DWORD existing = GetFileAttributesW(targetDll.c_str());
    if (existing != INVALID_FILE_ATTRIBUTES) {
        if ((existing & FILE_ATTRIBUTE_REPARSE_POINT) != 0 || !HasTrustedOwner(targetDll, false))
            DeleteFileW(targetDll.c_str());
    }

    std::wstring diskSha;
    if (!FileSha256Hex(targetDll, diskSha) || _wcsicmp(diskSha.c_str(), expectedSha) != 0) {
        HANDLE f = CreateFileW(targetDll.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
        if (f == INVALID_HANDLE_VALUE) return 15;
        DWORD wr = 0;
        BOOL wrote = WriteFile(f, bytes, (DWORD)len, &wr, nullptr);
        CloseHandle(f);
        if (!wrote || wr != len) { DeleteFileW(targetDll.c_str()); return 16; }
    }
    if (!IsNotReparsePoint(targetDll) || !ApplyProtectedAcl(targetDll, false)) {
        DeleteFileW(targetDll.c_str());
        return 17;
    }
    if (!FileSha256Hex(targetDll, diskSha) || _wcsicmp(diskSha.c_str(), expectedSha) != 0) {
        DeleteFileW(targetDll.c_str());
        return 18;
    }

    CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);
    HRESULT hr = InvokeDllEntry(targetDll, "DllRegisterServer");
    CoUninitialize();
    if (FAILED(hr)) return 19;

    std::wstring clsidKey = std::wstring(L"SOFTWARE\\Classes\\CLSID\\") + CLSID_PFlowTextService_STR;
    HKEY hk = nullptr;
    if (RegCreateKeyExW(HKEY_LOCAL_MACHINE, clsidKey.c_str(), 0, nullptr, 0, KEY_WRITE | KEY_WOW64_64KEY, nullptr, &hk, nullptr) != ERROR_SUCCESS)
        return 21;
    DWORD proto = PFLOW_TS_PROTO_VERSION;
    LONG r1 = RegSetValueExW(hk, L"Sha256", 0, REG_SZ, reinterpret_cast<const BYTE*>(memSha.c_str()), (DWORD)((memSha.size() + 1) * sizeof(wchar_t)));
    LONG r2 = RegSetValueExW(hk, L"ProtocolVersion", 0, REG_DWORD, reinterpret_cast<const BYTE*>(&proto), sizeof(proto));
    RegDeleteValueW(hk, L"HostExe");
    RegCloseKey(hk);
    if (r1 != ERROR_SUCCESS || r2 != ERROR_SUCCESS) return 22;

    // Sweep older hash folders strictly inside the admin-owned TextService folder.
    WIN32_FIND_DATAW fd = {};
    HANDLE h = FindFirstFileW((tsRoot + L"\\*").c_str(), &fd);
    if (h != INVALID_HANDLE_VALUE) {
        do {
            if (wcscmp(fd.cFileName, L".") == 0 || wcscmp(fd.cFileName, L"..") == 0) continue;
            if ((fd.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) == 0) continue;
            std::wstring child = tsRoot + L"\\" + fd.cFileName;
            if (_wcsicmp(child.c_str(), verDir.c_str()) == 0) continue;
            DeleteTrustedTree(child, true);
        } while (FindNextFileW(h, &fd));
        FindClose(h);
    }
    return 0;
}

static int DoUnregister() {
    std::wstring pfDir;
    if (!ReadHklmProgramFiles(pfDir) || !VerifyProgramFilesChain(pfDir)) return 20;
    std::wstring appRoot = pfDir + L"\\pFlow";
    std::wstring tsRoot = appRoot + L"\\TextService";
    std::wstring clsidKey = std::wstring(L"SOFTWARE\\Classes\\CLSID\\") + CLSID_PFlowTextService_STR;
    std::wstring inprocKey = clsidKey + L"\\InprocServer32";
    std::wstring tipKey = std::wstring(L"SOFTWARE\\Microsoft\\CTF\\TIP\\") + CLSID_PFlowTextService_STR;

    HKEY hk = nullptr;
    if (RegOpenKeyExW(HKEY_LOCAL_MACHINE, inprocKey.c_str(), 0, KEY_READ | KEY_WOW64_64KEY, &hk) == ERROR_SUCCESS) {
        wchar_t regPath[1024] = {};
        DWORD type = 0, bytes = sizeof(regPath) - sizeof(wchar_t);
        if (RegQueryValueExW(hk, nullptr, nullptr, &type, reinterpret_cast<LPBYTE>(regPath), &bytes) == ERROR_SUCCESS && type == REG_SZ) {
            regPath[1023] = L'\0';
            std::wstring dll(regPath);
            if (IsUnderPrefix(dll, tsRoot) && IsNotReparsePoint(dll) && HasTrustedOwner(dll, false)) {
                CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);
                InvokeDllEntry(dll, "DllUnregisterServer");
                CoUninitialize();
            }
        }
        RegCloseKey(hk);
    }

    RegDeleteTreeW(HKEY_LOCAL_MACHINE, clsidKey.c_str());
    RegDeleteTreeW(HKEY_LOCAL_MACHINE, tipKey.c_str());

    if (GetFileAttributesW(tsRoot.c_str()) != INVALID_FILE_ATTRIBUTES) {
        DeleteTrustedTree(tsRoot, true);
    }
    std::wstring selfHelper = appRoot + L"\\pFlowTextServiceHelper.exe";
    if (GetFileAttributesW(selfHelper.c_str()) != INVALID_FILE_ATTRIBUTES && IsNotReparsePoint(selfHelper) && HasTrustedOwner(selfHelper, false)) {
        if (!DeleteFileW(selfHelper.c_str()))
            MoveFileExW(selfHelper.c_str(), nullptr, MOVEFILE_DELAY_UNTIL_REBOOT);
    }
    if (GetFileAttributesW(appRoot.c_str()) != INVALID_FILE_ATTRIBUTES && IsNotReparsePoint(appRoot) && HasTrustedOwner(appRoot, false)) {
        if (!RemoveDirectoryW(appRoot.c_str()))
            MoveFileExW(appRoot.c_str(), nullptr, MOVEFILE_DELAY_UNTIL_REBOOT);
    }
    return 0;
}

int wmain(int argc, wchar_t** argv) {
    SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (argc != 2) return 2;
    if (wcscmp(argv[1], L"--register") == 0) return DoRegister();
    if (wcscmp(argv[1], L"--unregister") == 0) return DoUnregister();
    return 2;
}
