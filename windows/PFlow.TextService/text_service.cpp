#include "protocol.h"
#include <olectl.h>
#include <sddl.h>
#include <new>
#include <string.h>
#include <string>
#include <vector>
#include <deque>

static HINSTANCE g_hInst = nullptr;
static LONG g_dllRefs = 0;

static const UINT WM_PFLOW_MARK  = WM_APP + 1;
static const UINT WM_PFLOW_CLEAR = WM_APP + 2;
static const UINT WM_PFLOW_QUERY = WM_APP + 3;

static uint16_t ReadU16(const uint8_t* p) { return (uint16_t)(p[0] | (p[1] << 8)); }
static uint32_t ReadU32(const uint8_t* p) {
    return (uint32_t)p[0] | ((uint32_t)p[1] << 8) | ((uint32_t)p[2] << 16) | ((uint32_t)p[3] << 24);
}
static uint64_t ReadU64(const uint8_t* p) {
    return (uint64_t)ReadU32(p) | ((uint64_t)ReadU32(p + 4) << 32);
}
static void WriteU16(uint8_t* p, uint16_t v) { p[0] = (uint8_t)v; p[1] = (uint8_t)(v >> 8); }
static void WriteU32(uint8_t* p, uint32_t v) {
    p[0] = (uint8_t)v; p[1] = (uint8_t)(v >> 8); p[2] = (uint8_t)(v >> 16); p[3] = (uint8_t)(v >> 24);
}
static void WriteU64(uint8_t* p, uint64_t v) { WriteU32(p, (uint32_t)v); WriteU32(p + 4, (uint32_t)(v >> 32)); }

static std::wstring Utf8ToWide(const uint8_t* data, size_t len) {
    if (!data || len == 0) return L"";
    int n = MultiByteToWideChar(CP_UTF8, 0, reinterpret_cast<const char*>(data), (int)len, nullptr, 0);
    if (n <= 0) return L"";
    std::wstring w((size_t)n, L'\0');
    MultiByteToWideChar(CP_UTF8, 0, reinterpret_cast<const char*>(data), (int)len, &w[0], n);
    return w;
}

static bool GetTokenIntegrityRid(HANDLE tok, DWORD& ridOut) {
    DWORD needed = 0;
    GetTokenInformation(tok, TokenIntegrityLevel, nullptr, 0, &needed);
    if (needed == 0) return false;
    std::vector<uint8_t> buf(needed);
    if (!GetTokenInformation(tok, TokenIntegrityLevel, buf.data(), needed, &needed)) return false;
    auto* tml = reinterpret_cast<TOKEN_MANDATORY_LABEL*>(buf.data());
    if (!tml || !tml->Label.Sid) return false;
    PUCHAR count = GetSidSubAuthorityCount(tml->Label.Sid);
    if (!count || *count == 0) return false;
    ridOut = *GetSidSubAuthority(tml->Label.Sid, (DWORD)(*count - 1));
    return true;
}

static bool GetCurrentUserSidSessionAndIl(std::wstring& sidOut, DWORD& sessionOut, DWORD& ilOut) {
    HANDLE tok = nullptr;
    if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &tok)) return false;
    DWORD needed = 0;
    GetTokenInformation(tok, TokenUser, nullptr, 0, &needed);
    bool ok = false;
    if (needed > 0 && GetTokenIntegrityRid(tok, ilOut)) {
        std::vector<uint8_t> buf(needed);
        if (GetTokenInformation(tok, TokenUser, buf.data(), needed, &needed)) {
            auto* tu = reinterpret_cast<TOKEN_USER*>(buf.data());
            LPWSTR sidStr = nullptr;
            if (ConvertSidToStringSidW(tu->User.Sid, &sidStr) && sidStr) {
                sessionOut = 0;
                ProcessIdToSessionId(GetCurrentProcessId(), &sessionOut);
                sidOut = sidStr;
                LocalFree(sidStr);
                ok = true;
            }
        }
    }
    CloseHandle(tok);
    return ok;
}

static bool VerifyServerPipe(HANDLE h) {
    ULONG serverPid = 0;
    if (!GetNamedPipeServerProcessId(h, &serverPid) || serverPid == 0) return false;

    DWORD mySess = 0, srvSess = 0;
    if (!ProcessIdToSessionId(GetCurrentProcessId(), &mySess)) return false;
    if (!ProcessIdToSessionId(serverPid, &srvSess) || srvSess != mySess) return false;

    HANDLE srvProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, serverPid);
    if (!srvProc) return false;

    bool ok = false;
    HANDLE myTok = nullptr, srvTok = nullptr;
    if (OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &myTok)
        && OpenProcessToken(srvProc, TOKEN_QUERY, &srvTok)) {
        DWORD myNeed = 0, srvNeed = 0;
        GetTokenInformation(myTok, TokenUser, nullptr, 0, &myNeed);
        GetTokenInformation(srvTok, TokenUser, nullptr, 0, &srvNeed);
        DWORD myIl = 0, srvIl = 0;
        if (myNeed > 0 && srvNeed > 0 && GetTokenIntegrityRid(myTok, myIl) && GetTokenIntegrityRid(srvTok, srvIl) && myIl == srvIl) {
            std::vector<uint8_t> myBuf(myNeed), srvBuf(srvNeed);
            if (GetTokenInformation(myTok, TokenUser, myBuf.data(), myNeed, &myNeed)
                && GetTokenInformation(srvTok, TokenUser, srvBuf.data(), srvNeed, &srvNeed)) {
                auto* myU = reinterpret_cast<TOKEN_USER*>(myBuf.data());
                auto* srvU = reinterpret_cast<TOKEN_USER*>(srvBuf.data());
                if (EqualSid(myU->User.Sid, srvU->User.Sid)) ok = true;
            }
        }
    }
    if (srvTok) CloseHandle(srvTok);
    if (myTok) CloseHandle(myTok);
    CloseHandle(srvProc);
    return ok;
}

static bool OverlappedWriteAll(HANDLE h, const uint8_t* data, DWORD len, HANDLE stopEv, DWORD timeoutMs = 400) {
    DWORD off = 0;
    while (off < len) {
        OVERLAPPED ov = {};
        ov.hEvent = CreateEventW(nullptr, TRUE, FALSE, nullptr);
        if (!ov.hEvent) return false;
        DWORD written = 0;
        BOOL ok = WriteFile(h, data + off, len - off, &written, &ov);
        if (!ok && GetLastError() == ERROR_IO_PENDING) {
            HANDLE hs[2] = { ov.hEvent, stopEv };
            DWORD w = WaitForMultipleObjects(stopEv ? 2 : 1, hs, FALSE, timeoutMs);
            if (w == WAIT_OBJECT_0) {
                ok = GetOverlappedResult(h, &ov, &written, FALSE);
            } else {
                CancelIoEx(h, &ov);
                GetOverlappedResult(h, &ov, &written, TRUE);
                ok = FALSE;
            }
        }
        CloseHandle(ov.hEvent);
        if (!ok || written == 0) return false;
        off += written;
    }
    return true;
}

struct OutFrame {
    uint8_t data[40];
    uint32_t len;
};

// Display attribute: dotted underline for composing text.

class PFlowDisplayAttrInfo : public ITfDisplayAttributeInfo {
    LONG _ref = 1;
public:
    PFlowDisplayAttrInfo() { InterlockedIncrement(&g_dllRefs); }
    ~PFlowDisplayAttrInfo() { InterlockedDecrement(&g_dllRefs); }
    STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override {
        if (!ppv) return E_INVALIDARG;
        if (IsEqualIID(riid, IID_IUnknown) || IsEqualIID(riid, IID_ITfDisplayAttributeInfo)) {
            *ppv = static_cast<ITfDisplayAttributeInfo*>(this);
            AddRef();
            return S_OK;
        }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }
    STDMETHODIMP_(ULONG) AddRef() override { return InterlockedIncrement(&_ref); }
    STDMETHODIMP_(ULONG) Release() override {
        LONG r = InterlockedDecrement(&_ref);
        if (r == 0) delete this;
        return r;
    }
    STDMETHODIMP GetGUID(GUID* pguid) override {
        if (!pguid) return E_INVALIDARG;
        *pguid = GUID_PFlowComposingAttr;
        return S_OK;
    }
    STDMETHODIMP GetDescription(BSTR* pbstrDesc) override {
        if (!pbstrDesc) return E_INVALIDARG;
        *pbstrDesc = SysAllocString(L"pFlow Live Composing");
        return *pbstrDesc ? S_OK : E_OUTOFMEMORY;
    }
    STDMETHODIMP GetAttributeInfo(TF_DISPLAYATTRIBUTE* pda) override {
        if (!pda) return E_INVALIDARG;
        pda->crText.type = TF_CT_NONE;
        pda->crBk.type = TF_CT_NONE;
        pda->lsStyle = TF_LS_DOT;
        pda->fBoldLine = FALSE;
        pda->crLine.type = TF_CT_NONE;
        pda->bAttr = TF_ATTR_INPUT;
        return S_OK;
    }
    STDMETHODIMP SetAttributeInfo(const TF_DISPLAYATTRIBUTE*) override { return E_NOTIMPL; }
    STDMETHODIMP Reset() override { return S_OK; }
};

class PFlowEnumDisplayAttr : public IEnumTfDisplayAttributeInfo {
    LONG _ref = 1;
    LONG _idx = 0;
public:
    PFlowEnumDisplayAttr() { InterlockedIncrement(&g_dllRefs); }
    ~PFlowEnumDisplayAttr() { InterlockedDecrement(&g_dllRefs); }
    STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override {
        if (!ppv) return E_INVALIDARG;
        if (IsEqualIID(riid, IID_IUnknown) || IsEqualIID(riid, IID_IEnumTfDisplayAttributeInfo)) {
            *ppv = static_cast<IEnumTfDisplayAttributeInfo*>(this);
            AddRef();
            return S_OK;
        }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }
    STDMETHODIMP_(ULONG) AddRef() override { return InterlockedIncrement(&_ref); }
    STDMETHODIMP_(ULONG) Release() override {
        LONG r = InterlockedDecrement(&_ref);
        if (r == 0) delete this;
        return r;
    }
    STDMETHODIMP Clone(IEnumTfDisplayAttributeInfo** ppEnum) override {
        if (!ppEnum) return E_INVALIDARG;
        auto* c = new (std::nothrow) PFlowEnumDisplayAttr();
        if (!c) { *ppEnum = nullptr; return E_OUTOFMEMORY; }
        c->_idx = _idx;
        *ppEnum = c;
        return S_OK;
    }
    STDMETHODIMP Next(ULONG ulCount, ITfDisplayAttributeInfo** rgInfo, ULONG* pcFetched) override {
        ULONG fetched = 0;
        while (fetched < ulCount && _idx == 0) {
            auto* info = new (std::nothrow) PFlowDisplayAttrInfo();
            if (!info) { if (pcFetched) *pcFetched = fetched; return E_OUTOFMEMORY; }
            rgInfo[fetched++] = info;
            _idx++;
        }
        if (pcFetched) *pcFetched = fetched;
        return (fetched == ulCount) ? S_OK : S_FALSE;
    }
    STDMETHODIMP Reset() override { _idx = 0; return S_OK; }
    STDMETHODIMP Skip(ULONG ulCount) override { _idx += (LONG)ulCount; return _idx <= 1 ? S_OK : S_FALSE; }
};

// Main TSF speech text service.

class PFlowTextService
    : public PFlow_ITfTextInputProcessorEx
    , public ITfThreadMgrEventSink
    , public ITfCompositionSink
    , public PFlow_ITfDisplayAttributeProvider
{
public:
    LONG _ref = 1;
    ITfThreadMgr* _tm = nullptr;
    TfClientId _tid = TF_CLIENTID_NULL;
    DWORD _threadMgrSinkCookie = TF_INVALID_COOKIE;

    ITfComposition* _comp = nullptr;
    ITfContext* _compCtx = nullptr;
    TfGuidAtom _dispAtom = TF_INVALID_GUIDATOM;

    // Take state (UI thread only, _clearedToken guarded by _cs)
    uint64_t _activeToken = 0;
    uint64_t _clearedToken = 0;
    uint32_t _lastSeq = 0;
    bool _lastTermLeftover = false;
    uint32_t _nextContextId = 1;
    struct CtxEntry { ITfContext* ctx; uint32_t id; };
    CtxEntry _ctxRing[32] = {};
    uint32_t _ctxRingPos = 0;

    HWND _msgWnd = nullptr;
    HANDLE _pipeThread = nullptr;
    HANDLE _stopEvent = nullptr;
    HANDLE _outEvent = nullptr;
    HANDLE _pipe = INVALID_HANDLE_VALUE;
    std::deque<OutFrame> _outQueue;
    CRITICAL_SECTION _cs;
    DWORD _pid = 0;

    // Coalesced pending Mark (newest replaces older)
    bool _hasPendingMark = false;
    bool _markPosted = false;
    uint64_t _pendingMarkToken = 0;
    uint32_t _pendingMarkSeq = 0;
    std::wstring _pendingMarkText;

    // Pending Clear
    bool _hasPendingClear = false;
    uint64_t _pendingClearToken = 0;
    uint32_t _pendingClearSeq = 0;

    uint32_t ContextIdFor(ITfContext* ctx) {
        if (!ctx) return 0;
        for (int i = 0; i < 32; i++) {
            if (_ctxRing[i].ctx == ctx && _ctxRing[i].id != 0) return _ctxRing[i].id;
        }
        uint32_t id = _nextContextId++;
        if (_nextContextId == 0) _nextContextId = 1;
        _ctxRing[_ctxRingPos] = { ctx, id };
        _ctxRingPos = (_ctxRingPos + 1) & 31u;
        return id;
    }

    PFlowTextService() {
        InterlockedIncrement(&g_dllRefs);
        InitializeCriticalSection(&_cs);
        _pid = GetCurrentProcessId();
    }
    ~PFlowTextService() {
        Cleanup();
        DeleteCriticalSection(&_cs);
        InterlockedDecrement(&g_dllRefs);
    }

    void SendFrame(uint16_t type, const uint8_t* payload, uint32_t payloadLen) {
        uint32_t bodyLen = 4 + payloadLen;
        if (bodyLen > PFLOW_TS_MAX_FRAME) return;
        OutFrame frame = {};
        if (4 + bodyLen > sizeof(frame.data)) return;
        WriteU32(frame.data, bodyLen);
        WriteU16(frame.data + 4, PFLOW_TS_PROTO_VERSION);
        WriteU16(frame.data + 6, type);
        if (payloadLen > 0) memcpy(frame.data + 8, payload, payloadLen);
        frame.len = 4 + bodyLen;
        EnterCriticalSection(&_cs);
        if (_pipe != INVALID_HANDLE_VALUE) {
            if (_outQueue.size() >= 32) _outQueue.pop_front();
            _outQueue.push_back(frame);
            if (_outEvent) SetEvent(_outEvent);
        }
        LeaveCriticalSection(&_cs);
    }

    void SendFocus(HWND hwnd, uint32_t flags, uint32_t contextId) {
        uint8_t p[20];
        WriteU64(p, (uint64_t)(uintptr_t)hwnd);
        WriteU32(p + 8, _pid);
        WriteU32(p + 12, flags);
        WriteU32(p + 16, contextId);
        SendFrame(MSG_FOCUS, p, sizeof(p));
    }

    void SendAck(uint64_t token, uint32_t seq, uint32_t ackFlags, uint32_t charCount) {
        uint8_t p[20];
        WriteU64(p, token);
        WriteU32(p + 8, seq);
        WriteU32(p + 12, ackFlags);
        WriteU32(p + 16, charCount);
        SendFrame(MSG_ACK, p, sizeof(p));
    }

    void SendTerminated(uint64_t token, uint32_t seq, uint32_t ackFlags) {
        uint8_t p[16];
        WriteU64(p, token);
        WriteU32(p + 8, seq);
        WriteU32(p + 12, ackFlags);
        SendFrame(MSG_TERMINATED, p, sizeof(p));
    }

    // IUnknown
    STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override {
        if (!ppv) return E_INVALIDARG;
        if (IsEqualIID(riid, IID_IUnknown) || IsEqualIID(riid, IID_ITfTextInputProcessor) ||
            IsEqualIID(riid, PFLOW_IID_ITfTextInputProcessorEx)) {
            *ppv = static_cast<PFlow_ITfTextInputProcessorEx*>(this);
        } else if (IsEqualIID(riid, IID_ITfThreadMgrEventSink)) {
            *ppv = static_cast<ITfThreadMgrEventSink*>(this);
        } else if (IsEqualIID(riid, IID_ITfCompositionSink)) {
            *ppv = static_cast<ITfCompositionSink*>(this);
        } else if (IsEqualIID(riid, PFLOW_IID_ITfDisplayAttributeProvider)) {
            *ppv = static_cast<PFlow_ITfDisplayAttributeProvider*>(this);
        } else {
            *ppv = nullptr;
            return E_NOINTERFACE;
        }
        AddRef();
        return S_OK;
    }
    STDMETHODIMP_(ULONG) AddRef() override { return InterlockedIncrement(&_ref); }
    STDMETHODIMP_(ULONG) Release() override {
        LONG r = InterlockedDecrement(&_ref);
        if (r == 0) delete this;
        return r;
    }

    // ITfDisplayAttributeProvider
    STDMETHODIMP EnumDisplayAttributeInfo(IEnumTfDisplayAttributeInfo** ppEnum) override {
        if (!ppEnum) return E_INVALIDARG;
        *ppEnum = new (std::nothrow) PFlowEnumDisplayAttr();
        return *ppEnum ? S_OK : E_OUTOFMEMORY;
    }
    STDMETHODIMP GetDisplayAttributeInfo(REFGUID guid, ITfDisplayAttributeInfo** ppInfo) override {
        if (!ppInfo) return E_INVALIDARG;
        if (IsEqualGUID(guid, GUID_PFlowComposingAttr)) {
            *ppInfo = new (std::nothrow) PFlowDisplayAttrInfo();
            return *ppInfo ? S_OK : E_OUTOFMEMORY;
        }
        *ppInfo = nullptr;
        return E_INVALIDARG;
    }

    enum class EditOp { Mark, Clear, QueryFocus };

    class EditSession : public ITfEditSession {
        LONG _ref = 1;
        PFlowTextService* _tip;
        ITfContext* _ctx;
        EditOp _op;
        uint64_t _token;
        uint32_t _seq;
        std::wstring _text;
    public:
        EditSession(PFlowTextService* tip, ITfContext* ctx, EditOp op, uint64_t token, uint32_t seq, std::wstring text)
            : _tip(tip), _ctx(ctx), _op(op), _token(token), _seq(seq), _text(std::move(text)) {
            _tip->AddRef();
            if (_ctx) _ctx->AddRef();
        }
        ~EditSession() {
            if (_ctx) _ctx->Release();
            _tip->Release();
        }
        STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override {
            if (!ppv) return E_INVALIDARG;
            if (IsEqualIID(riid, IID_IUnknown) || IsEqualIID(riid, IID_ITfEditSession)) {
                *ppv = static_cast<ITfEditSession*>(this);
                AddRef();
                return S_OK;
            }
            *ppv = nullptr;
            return E_NOINTERFACE;
        }
        STDMETHODIMP_(ULONG) AddRef() override { return InterlockedIncrement(&_ref); }
        STDMETHODIMP_(ULONG) Release() override {
            LONG r = InterlockedDecrement(&_ref);
            if (r == 0) delete this;
            return r;
        }
        STDMETHODIMP DoEditSession(TfEditCookie ec) override {
            if (_op == EditOp::Mark) _tip->DoMark(ec, _ctx, _token, _seq, _text);
            else if (_op == EditOp::Clear) _tip->DoClear(ec, _ctx, _token, _seq);
            else if (_op == EditOp::QueryFocus) _tip->DoQueryFocus(ec, _ctx);
            return S_OK;
        }
    };

    void ApplyDisplayAttr(TfEditCookie ec, ITfContext* ctx, ITfRange* range, bool set) {
        if (_dispAtom == TF_INVALID_GUIDATOM || !ctx || !range) return;
        ITfProperty* prop = nullptr;
        if (SUCCEEDED(ctx->GetProperty(GUID_PROP_ATTRIBUTE, &prop)) && prop) {
            if (set) {
                VARIANT var;
                VariantInit(&var);
                var.vt = VT_I4;
                var.lVal = (LONG)_dispAtom;
                prop->SetValue(ec, range, &var);
            } else {
                prop->Clear(ec, range);
            }
            prop->Release();
        }
    }

    void ClearExistingComposition(TfEditCookie ec, ITfContext* ctx, bool* leftoverOut) {
        if (leftoverOut) *leftoverOut = false;
        if (!_comp) return;
        // M1: edit cookie belongs to ctx; never clear _comp using another context's cookie.
        if (_compCtx && ctx && _compCtx != ctx) {
            ScheduleClearOnContext(_compCtx, false);
            return;
        }
        ITfContext* useCtx = _compCtx ? _compCtx : ctx;
        ITfRange* range = nullptr;
        HRESULT hr = _comp->GetRange(&range);
        if (SUCCEEDED(hr) && range) {
            if (useCtx) ApplyDisplayAttr(ec, useCtx, range, false);
            hr = range->SetText(ec, 0, L"", 0);
            if (FAILED(hr) && leftoverOut) *leftoverOut = true;
            if (useCtx) {
                ITfRange* caret = nullptr;
                if (SUCCEEDED(range->Clone(&caret)) && caret) {
                    caret->Collapse(ec, TF_ANCHOR_START);
                    TF_SELECTION sel = {};
                    sel.range = caret;
                    sel.style.ase = TF_AE_NONE;
                    sel.style.fInterimChar = FALSE;
                    useCtx->SetSelection(ec, 1, &sel);
                    caret->Release();
                }
            }
            range->Release();
        } else if (leftoverOut) {
            *leftoverOut = true;
        }
        _comp->EndComposition(ec);
        _comp->Release();
        _comp = nullptr;
        if (_compCtx) { _compCtx->Release(); _compCtx = nullptr; }
    }

    void DoMark(TfEditCookie ec, ITfContext* ctx, uint64_t token, uint32_t seq, const std::wstring& text) {
        if (!ctx || token == 0) {
            SendAck(token, seq, 0, 0);
            return;
        }
        bool cleared = false;
        EnterCriticalSection(&_cs);
        cleared = (_clearedToken != 0 && token == _clearedToken);
        LeaveCriticalSection(&_cs);
        if (cleared) return;
        // Reject stale sequence for the same take token
        if (token == _activeToken && seq <= _lastSeq) {
            return;
        }
        // New take token or context switch: clear any stale composition first
        if (token != _activeToken) {
            if (_comp && _compCtx == ctx) ClearExistingComposition(ec, ctx, nullptr);
            else if (_comp && _compCtx != ctx) {
                ScheduleClearOnContext(_compCtx, false);
                SendAck(token, seq, 0, 0);
                return;
            }
            _activeToken = token;
            _lastSeq = 0;
            _lastTermLeftover = false;
        } else if (_comp && _compCtx != ctx) {
            ScheduleClearOnContext(_compCtx, false);
            SendAck(token, seq, 0, 0);
            return;
        }
        _lastSeq = seq;

        HRESULT hr = S_OK;
        if (!_comp) {
            ITfRange* startRange = nullptr;
            ITfInsertAtSelection* ias = nullptr;
            if (SUCCEEDED(ctx->QueryInterface(IID_ITfInsertAtSelection, (void**)&ias)) && ias) {
                hr = ias->InsertTextAtSelection(ec, TF_IAS_QUERYONLY, nullptr, 0, &startRange);
                ias->Release();
            }
            if (!startRange) {
                TF_SELECTION sel = {};
                ULONG fetched = 0;
                if (SUCCEEDED(ctx->GetSelection(ec, TF_DEFAULT_SELECTION, 1, &sel, &fetched)) && fetched == 1 && sel.range) {
                    startRange = sel.range;
                }
            }
            if (!startRange) {
                SendAck(token, seq, 0, 0);
                return;
            }
            ITfContextComposition* cc = nullptr;
            hr = ctx->QueryInterface(IID_ITfContextComposition, (void**)&cc);
            if (SUCCEEDED(hr) && cc) {
                hr = cc->StartComposition(ec, startRange, static_cast<ITfCompositionSink*>(this), &_comp);
                cc->Release();
            }
            startRange->Release();
            if (FAILED(hr) || !_comp) {
                SendAck(token, seq, 0, 0);
                return;
            }
            _compCtx = ctx;
            _compCtx->AddRef();
        }

        ITfRange* range = nullptr;
        hr = _comp->GetRange(&range);
        if (SUCCEEDED(hr) && range) {
            hr = range->SetText(ec, 0, text.c_str(), (LONG)text.size());
            if (SUCCEEDED(hr)) {
                ApplyDisplayAttr(ec, ctx, range, true);
                ITfRange* caret = nullptr;
                if (SUCCEEDED(range->Clone(&caret)) && caret) {
                    caret->Collapse(ec, TF_ANCHOR_END);
                    TF_SELECTION sel = {};
                    sel.range = caret;
                    sel.style.ase = TF_AE_NONE;
                    sel.style.fInterimChar = FALSE;
                    ctx->SetSelection(ec, 1, &sel);
                    caret->Release();
                }
            }
            range->Release();
        }
        uint32_t flags = SUCCEEDED(hr) ? (ACK_OK | ACK_COMPOSING) : 0;
        SendAck(token, seq, flags, SUCCEEDED(hr) ? (uint32_t)text.size() : 0);
    }

    void DoClear(TfEditCookie ec, ITfContext* ctx, uint64_t token, uint32_t seq) {
        if (token != 0 && _activeToken != 0 && token != _activeToken && _comp != nullptr) {
            // Stale clear for an older take; never disturb the newer take.
            return;
        }
        uint64_t markCleared = token != 0 ? token : _activeToken;
        if (markCleared != 0) {
            EnterCriticalSection(&_cs);
            _clearedToken = markCleared;
            if (_hasPendingMark && _pendingMarkToken == markCleared) {
                _hasPendingMark = false;
                _pendingMarkText.clear();
            }
            LeaveCriticalSection(&_cs);
        }
        if (_comp && _compCtx && ctx != _compCtx) {
            // M1: re-dispatch clear onto the composition's own context instead of using a mismatched cookie.
            ScheduleClearOnContext(_compCtx, false, token, seq);
            return;
        }
        bool leftover = false;
        if (_comp) {
            ClearExistingComposition(ec, ctx, &leftover);
        } else if (token == _activeToken && token != 0) {
            leftover = _lastTermLeftover;
        }
        if (token == _activeToken || token == 0) {
            _lastTermLeftover = false;
            if (token == 0) { _activeToken = 0; _lastSeq = 0; }
            else if (seq > _lastSeq) _lastSeq = seq;
        }
        if (token != 0) {
            uint32_t flags = ACK_OK | ACK_CLEARED | (leftover ? ACK_LEFTOVER : 0);
            SendAck(token, seq, flags, 0);
        }
    }

    void ScheduleClearOnContext(ITfContext* ctx, bool sync = false, uint64_t token = 0, uint32_t seq = 0) {
        if (!ctx || !_comp) return;
        auto* es = new (std::nothrow) EditSession(this, ctx, EditOp::Clear, token, seq, L"");
        if (!es) return;
        HRESULT hrSession = E_FAIL;
        DWORD flags = (sync ? TF_ES_SYNC : TF_ES_ASYNCDONTCARE) | TF_ES_READWRITE;
        ctx->RequestEditSession(_tid, es, flags, &hrSession);
        es->Release();
    }

    static bool ReadCompartmentDword(IUnknown* unk, REFGUID guid, DWORD* outVal) {
        *outVal = 0;
        if (!unk) return false;
        ITfCompartmentMgr* cm = nullptr;
        if (FAILED(unk->QueryInterface(IID_ITfCompartmentMgr, (void**)&cm)) || !cm) return false;
        ITfCompartment* comp = nullptr;
        bool ok = false;
        if (SUCCEEDED(cm->GetCompartment(guid, &comp)) && comp) {
            VARIANT v;
            VariantInit(&v);
            if (SUCCEEDED(comp->GetValue(&v)) && v.vt == VT_I4) {
                *outVal = (DWORD)v.lVal;
                ok = true;
            }
            VariantClear(&v);
            comp->Release();
        }
        cm->Release();
        return ok;
    }

    void DoQueryFocus(TfEditCookie ec, ITfContext* ctx) {
        // Never reads document text. Reports window, process, and capability/scope bits only.
        TF_STATUS st = {};
        if (ctx) ctx->GetStatus(&st);
        bool readonly = (st.dwDynamicFlags & TS_SD_READONLY) != 0;

        DWORD emptyCtx = 0, kbdDis = 0;
        ReadCompartmentDword(ctx, GUID_COMPARTMENT_EMPTYCONTEXT, &emptyCtx);
        ReadCompartmentDword(ctx, GUID_COMPARTMENT_KEYBOARD_DISABLED, &kbdDis);

        bool hasSel = false;
        bool isPassword = (emptyCtx != 0 && kbdDis != 0);
        bool otherComp = false;

        if (ctx) {
            // Check whether another input method currently holds a composition on this context
            if (_comp == nullptr) {
                ITfContextComposition* cc = nullptr;
                if (SUCCEEDED(ctx->QueryInterface(IID_ITfContextComposition, (void**)&cc)) && cc) {
                    IEnumITfCompositionView* en = nullptr;
                    if (SUCCEEDED(cc->EnumCompositions(&en)) && en) {
                        ITfCompositionView* view = nullptr;
                        ULONG fetched = 0;
                        if (en->Next(1, &view, &fetched) == S_OK && fetched == 1 && view) {
                            otherComp = true;
                            view->Release();
                        }
                        en->Release();
                    }
                    cc->Release();
                }
            }

            TF_SELECTION sel = {};
            ULONG fetched = 0;
            if (SUCCEEDED(ctx->GetSelection(ec, TF_DEFAULT_SELECTION, 1, &sel, &fetched)) && fetched == 1 && sel.range) {
                BOOL empty = TRUE;
                if (SUCCEEDED(sel.range->IsEmpty(ec, &empty))) hasSel = !empty;

                ITfReadOnlyProperty* prop = nullptr;
                if (SUCCEEDED(ctx->GetAppProperty(PFLOW_GUID_PROP_INPUTSCOPE, &prop)) && prop) {
                    VARIANT v;
                    VariantInit(&v);
                    if (SUCCEEDED(prop->GetValue(ec, sel.range, &v)) && v.vt == VT_UNKNOWN && v.punkVal) {
                        ITfInputScope* is = nullptr;
                        if (SUCCEEDED(v.punkVal->QueryInterface(PFLOW_IID_ITfInputScope, (void**)&is)) && is) {
                            InputScope* arr = nullptr;
                            UINT cnt = 0;
                            if (SUCCEEDED(is->GetInputScopes(&arr, &cnt)) && arr && cnt > 0) {
                                for (UINT i = 0; i < cnt; i++) {
                                    // Explicit password/PIN scopes only; bare IS_PRIVATE (61) is set by InPrivate/Incognito.
                                    if (arr[i] == IS_PASSWORD || arr[i] == IS_NUMERIC_PASSWORD || arr[i] == IS_ALPHANUMERIC_PIN) {
                                        isPassword = true;
                                    }
                                }
                                CoTaskMemFree(arr);
                            }
                            is->Release();
                        }
                    }
                    VariantClear(&v);
                    prop->Release();
                }
                sel.range->Release();
            }
        }

        HWND viewHwnd = nullptr;
        if (ctx) {
            ITfContextView* view = nullptr;
            if (SUCCEEDED(ctx->GetActiveView(&view)) && view) {
                view->GetWnd(&viewHwnd);
                view->Release();
            }
        }
        bool hasFocus = false;
        HWND root = ThreadFocusWindow(viewHwnd, hasFocus);

        uint32_t flags = FOCUS_HAS_DOC | (ctx ? FOCUS_HAS_CTX : 0) | (hasFocus ? FOCUS_HAS_FOCUS : 0);
        if (readonly) flags |= FOCUS_READONLY;
        if (isPassword) flags |= FOCUS_IS_PASSWORD;
        if (hasSel) flags |= FOCUS_HAS_SEL;
        if (otherComp) flags |= FOCUS_OTHER_COMP;
        if (ctx && !readonly && !emptyCtx && !isPassword) flags |= FOCUS_CAN_COMPOSE;
        SendFocus(root, flags, ContextIdFor(ctx));
    }

    static HWND ThreadFocusWindow(HWND viewHwnd, bool& hasFocus) {
        HWND focus = GetFocus();
        hasFocus = (focus != nullptr);
        HWND own = viewHwnd ? viewHwnd : focus;
        if (!own) return nullptr;
        HWND root = GetAncestor(own, GA_ROOT);
        return root ? root : own;
    }

    void ReportFocusForDoc(ITfDocumentMgr* pdim) {
        bool hasFocus = false;
        if (!pdim) {
            HWND root = ThreadFocusWindow(nullptr, hasFocus);
            SendFocus(root, hasFocus ? FOCUS_HAS_FOCUS : 0, 0);
            return;
        }
        ITfContext* ctx = nullptr;
        if (FAILED(pdim->GetTop(&ctx)) || !ctx) {
            HWND root = ThreadFocusWindow(nullptr, hasFocus);
            SendFocus(root, FOCUS_HAS_DOC | (hasFocus ? FOCUS_HAS_FOCUS : 0), 0);
            return;
        }
        auto* es = new (std::nothrow) EditSession(this, ctx, EditOp::QueryFocus, 0, 0, L"");
        if (!es) { ctx->Release(); return; }
        HRESULT hrSession = E_FAIL;
        HRESULT hr = ctx->RequestEditSession(_tid, es, TF_ES_ASYNCDONTCARE | TF_ES_READ, &hrSession);
        if (FAILED(hr)) {
            HWND root = ThreadFocusWindow(nullptr, hasFocus);
            SendFocus(root, FOCUS_HAS_DOC | FOCUS_HAS_CTX | (hasFocus ? FOCUS_HAS_FOCUS : 0), ContextIdFor(ctx));
        }
        es->Release();
        ctx->Release();
    }

    void OnUiMessage(UINT msg, LPARAM lp) {
        if (!_tm) return;
        ITfDocumentMgr* pdim = nullptr;
        _tm->GetFocus(&pdim);

        if (msg == WM_PFLOW_QUERY) {
            ReportFocusForDoc(pdim);
            if (pdim) pdim->Release();
            return;
        }

        if (msg == WM_PFLOW_MARK) {
            uint64_t token = 0; uint32_t seq = 0; std::wstring text; bool run = false;
            EnterCriticalSection(&_cs);
            _markPosted = false;
            if (_hasPendingMark) {
                _hasPendingMark = false;
                token = _pendingMarkToken;
                seq = _pendingMarkSeq;
                text = std::move(_pendingMarkText);
                _pendingMarkText.clear();
                run = true;
            }
            LeaveCriticalSection(&_cs);
            if (!run) { if (pdim) pdim->Release(); return; }

            ITfContext* ctx = nullptr;
            if (pdim) pdim->GetTop(&ctx);
            if (pdim) pdim->Release();
            if (!ctx) { SendAck(token, seq, 0, 0); return; }

            auto* es = new (std::nothrow) EditSession(this, ctx, EditOp::Mark, token, seq, std::move(text));
            if (!es) { SendAck(token, seq, 0, 0); ctx->Release(); return; }
            HRESULT hrSession = E_FAIL;
            if (FAILED(ctx->RequestEditSession(_tid, es, TF_ES_ASYNCDONTCARE | TF_ES_READWRITE, &hrSession))) {
                SendAck(token, seq, 0, 0);
            }
            es->Release();
            ctx->Release();
            return;
        }

        if (msg == WM_PFLOW_CLEAR) {
            bool forceClear = (lp == 1);
            uint64_t token = 0; uint32_t seq = 0; bool run = forceClear;
            if (!forceClear) {
                EnterCriticalSection(&_cs);
                if (_hasPendingClear) {
                    _hasPendingClear = false;
                    token = _pendingClearToken;
                    seq = _pendingClearSeq;
                    run = true;
                }
                LeaveCriticalSection(&_cs);
            } else {
                EnterCriticalSection(&_cs);
                _hasPendingMark = false;
                _pendingMarkText.clear();
                _hasPendingClear = false;
                LeaveCriticalSection(&_cs);
            }
            if (!run) { if (pdim) pdim->Release(); return; }

            ITfContext* ctx = nullptr;
            if (_compCtx) { ctx = _compCtx; ctx->AddRef(); }
            else if (pdim) { pdim->GetTop(&ctx); }
            if (pdim) pdim->Release();

            if (!_comp) {
                if (!forceClear) {
                    uint32_t flags = ACK_OK | ACK_CLEARED | ((token == _activeToken && _lastTermLeftover) ? ACK_LEFTOVER : 0);
                    if (token == _activeToken || token == 0) _lastTermLeftover = false;
                    SendAck(token, seq, flags, 0);
                } else {
                    _activeToken = 0; _lastSeq = 0; _lastTermLeftover = false;
                }
                if (ctx) ctx->Release();
                return;
            }
            if (!ctx) { if (!forceClear) SendAck(token, seq, 0, 0); return; }

            auto* es = new (std::nothrow) EditSession(this, ctx, EditOp::Clear, forceClear ? 0 : token, forceClear ? 0 : seq, L"");
            if (!es) { if (!forceClear) SendAck(token, seq, 0, 0); ctx->Release(); return; }
            HRESULT hrSession = E_FAIL;
            if (FAILED(ctx->RequestEditSession(_tid, es, TF_ES_ASYNCDONTCARE | TF_ES_READWRITE, &hrSession))) {
                if (!forceClear) SendAck(token, seq, 0, 0);
            }
            es->Release();
            ctx->Release();
        }
    }

    static LRESULT CALLBACK MsgWndProc(HWND hwnd, UINT msg, WPARAM wp, LPARAM lp) {
        if (msg == WM_NCCREATE) {
            auto* cs = reinterpret_cast<CREATESTRUCTW*>(lp);
            SetWindowLongPtrW(hwnd, GWLP_USERDATA, (LONG_PTR)cs->lpCreateParams);
            return TRUE;
        }
        auto* self = reinterpret_cast<PFlowTextService*>(GetWindowLongPtrW(hwnd, GWLP_USERDATA));
        if (self && (msg == WM_PFLOW_MARK || msg == WM_PFLOW_CLEAR || msg == WM_PFLOW_QUERY)) {
            self->OnUiMessage(msg, lp);
            return 0;
        }
        return DefWindowProcW(hwnd, msg, wp, lp);
    }

    void HandleFrame(const uint8_t* body, uint32_t bodyLen) {
        if (bodyLen < 4 || !_msgWnd) return;
        uint16_t ver = ReadU16(body);
        uint16_t type = ReadU16(body + 2);
        if (ver != PFLOW_TS_PROTO_VERSION) return;

        if (type == MSG_MARK) {
            if (bodyLen < 18) return;
            uint64_t token = ReadU64(body + 4);
            uint32_t seq = ReadU32(body + 12);
            uint16_t textLen = ReadU16(body + 16);
            if (18u + textLen != bodyLen) return;
            std::wstring text = Utf8ToWide(body + 18, textLen);
            bool needPost = false;
            EnterCriticalSection(&_cs);
            // Drop any update for a take whose clear has already been requested.
            if (token != 0 && token != _clearedToken) {
                _pendingMarkToken = token;
                _pendingMarkSeq = seq;
                _pendingMarkText = std::move(text);
                _hasPendingMark = true;
                if (!_markPosted) { _markPosted = true; needPost = true; }
            }
            LeaveCriticalSection(&_cs);
            if (needPost) PostMessageW(_msgWnd, WM_PFLOW_MARK, 0, 0);
        } else if (type == MSG_CLEAR) {
            if (bodyLen != 16) return;
            uint64_t token = ReadU64(body + 4);
            uint32_t seq = ReadU32(body + 12);
            EnterCriticalSection(&_cs);
            if (token != 0) _clearedToken = token;
            if (_hasPendingMark && _pendingMarkToken == token) {
                _hasPendingMark = false;
                _pendingMarkText.clear();
            }
            _pendingClearToken = token;
            _pendingClearSeq = seq;
            _hasPendingClear = true;
            LeaveCriticalSection(&_cs);
            PostMessageW(_msgWnd, WM_PFLOW_CLEAR, 0, 0);
        } else if (type == MSG_QUERY) {
            PostMessageW(_msgWnd, WM_PFLOW_QUERY, 0, 0);
        }
    }

    bool DrainOutQueue(HANDLE h) {
        while (true) {
            OutFrame frame = {};
            EnterCriticalSection(&_cs);
            if (_outQueue.empty()) {
                if (_outEvent) ResetEvent(_outEvent);
                LeaveCriticalSection(&_cs);
                return true;
            }
            frame = _outQueue.front();
            _outQueue.pop_front();
            LeaveCriticalSection(&_cs);
            if (!OverlappedWriteAll(h, frame.data, frame.len, _stopEvent, 400)) return false;
        }
    }

    bool ReadExactAndDrain(HANDLE h, uint8_t* dst, DWORD len, HANDLE readEv) {
        DWORD off = 0;
        while (off < len) {
            if (!DrainOutQueue(h)) return false;
            ResetEvent(readEv);
            OVERLAPPED ov = {};
            ov.hEvent = readEv;
            DWORD rd = 0;
            BOOL ok = ReadFile(h, dst + off, len - off, &rd, &ov);
            if (!ok) {
                if (GetLastError() != ERROR_IO_PENDING) return false;
                while (true) {
                    HANDLE hs[3] = { readEv, _stopEvent, _outEvent };
                    DWORD w = WaitForMultipleObjects(_outEvent ? 3 : 2, hs, FALSE, INFINITE);
                    if (w == WAIT_OBJECT_0) {
                        ok = GetOverlappedResult(h, &ov, &rd, FALSE);
                        break;
                    }
                    if (w == WAIT_OBJECT_0 + 2) {
                        if (!DrainOutQueue(h)) {
                            CancelIoEx(h, &ov);
                            GetOverlappedResult(h, &ov, &rd, TRUE);
                            return false;
                        }
                        continue;
                    }
                    CancelIoEx(h, &ov);
                    GetOverlappedResult(h, &ov, &rd, TRUE);
                    return false;
                }
            }
            if (!ok || rd == 0) return false;
            off += rd;
        }
        return true;
    }

    static DWORD WINAPI PipeThreadProc(LPVOID param) {
        auto* self = static_cast<PFlowTextService*>(param);
        std::wstring sidStr;
        DWORD sessionId = 0, ilRid = 0;
        if (!GetCurrentUserSidSessionAndIl(sidStr, sessionId, ilRid)) return 0;
        wchar_t sess[16], ilBuf[16];
        wsprintfW(sess, L"%lu", (unsigned long)sessionId);
        wsprintfW(ilBuf, L"%lu", (unsigned long)ilRid);
        std::wstring pipeName = std::wstring(L"\\\\.\\pipe\\pflow-live-v1-") + sidStr + L"-" + sess;
        std::wstring wakeName = std::wstring(L"Local\\pflow-live-wake-v1-") + sidStr + L"-" + sess + L"-" + ilBuf;

        HANDLE wakeEv = CreateEventW(nullptr, TRUE, FALSE, wakeName.c_str());
        if (!wakeEv) return 0;

        HANDLE readEv = CreateEventW(nullptr, TRUE, FALSE, nullptr);
        if (!readEv) { CloseHandle(wakeEv); return 0; }

        std::vector<uint8_t> body;
        while (WaitForSingleObject(self->_stopEvent, 0) != WAIT_OBJECT_0) {
            HANDLE ws[2] = { self->_stopEvent, wakeEv };
            if (WaitForMultipleObjects(2, ws, FALSE, INFINITE) != WAIT_OBJECT_0 + 1) break;
            HANDLE h = CreateFileW(
                pipeName.c_str(),
                GENERIC_READ | GENERIC_WRITE,
                0,
                nullptr,
                OPEN_EXISTING,
                FILE_FLAG_OVERLAPPED | SECURITY_SQOS_PRESENT | SECURITY_IDENTIFICATION,
                nullptr);
            if (h == INVALID_HANDLE_VALUE) {
                DWORD err = GetLastError();
                if (err == ERROR_FILE_NOT_FOUND) {
                    // pFlow is not running (or crashed): clear wake event and sleep until pFlow signals it.
                    ResetEvent(wakeEv);
                } else if (err == ERROR_PIPE_BUSY) {
                    WaitForSingleObject(self->_stopEvent, 150);
                } else {
                    WaitForSingleObject(self->_stopEvent, 30000);
                }
                continue;
            }
            if (!VerifyServerPipe(h)) {
                CloseHandle(h);
                WaitForSingleObject(self->_stopEvent, 30000);
                continue;
            }

            EnterCriticalSection(&self->_cs);
            self->_pipe = h;
            self->_outQueue.clear();
            if (self->_outEvent) ResetEvent(self->_outEvent);
            LeaveCriticalSection(&self->_cs);

            if (self->_msgWnd) PostMessageW(self->_msgWnd, WM_PFLOW_QUERY, 0, 0);

            uint8_t lenBuf[4];
            while (WaitForSingleObject(self->_stopEvent, 0) != WAIT_OBJECT_0) {
                if (!self->ReadExactAndDrain(h, lenBuf, 4, readEv)) break;
                uint32_t bodyLen = ReadU32(lenBuf);
                if (bodyLen < 4 || bodyLen > PFLOW_TS_MAX_FRAME) break;
                body.resize(bodyLen);
                if (!self->ReadExactAndDrain(h, body.data(), bodyLen, readEv)) break;
                self->HandleFrame(body.data(), bodyLen);
            }

            EnterCriticalSection(&self->_cs);
            if (self->_pipe == h) self->_pipe = INVALID_HANDLE_VALUE;
            self->_outQueue.clear();
            if (self->_outEvent) ResetEvent(self->_outEvent);
            LeaveCriticalSection(&self->_cs);
            CloseHandle(h);

            // Clear any open composition if pFlow died or disconnected mid-take.
            if (self->_msgWnd && WaitForSingleObject(self->_stopEvent, 0) != WAIT_OBJECT_0) {
                PostMessageW(self->_msgWnd, WM_PFLOW_CLEAR, 0, 1);
            }
            WaitForSingleObject(self->_stopEvent, 100);
        }

        CloseHandle(readEv);
        CloseHandle(wakeEv);
        return 0;
    }

    // ITfTextInputProcessor / ITfTextInputProcessorEx
    STDMETHODIMP Activate(ITfThreadMgr* ptim, TfClientId tid) override {
        return ActivateEx(ptim, tid, 0);
    }

    STDMETHODIMP ActivateEx(ITfThreadMgr* ptim, TfClientId tid, DWORD) override {
        _tm = ptim;
        if (_tm) _tm->AddRef();
        _tid = tid;

        ITfCategoryMgr* catMgr = nullptr;
        if (SUCCEEDED(CoCreateInstance(CLSID_TF_CategoryMgr, nullptr, CLSCTX_INPROC_SERVER,
                                       IID_ITfCategoryMgr, (void**)&catMgr)) && catMgr) {
            catMgr->RegisterGUID(GUID_PFlowComposingAttr, &_dispAtom);
            catMgr->Release();
        }

        ITfSource* src = nullptr;
        if (_tm && SUCCEEDED(_tm->QueryInterface(IID_ITfSource, (void**)&src)) && src) {
            src->AdviseSink(IID_ITfThreadMgrEventSink, static_cast<ITfThreadMgrEventSink*>(this), &_threadMgrSinkCookie);
            src->Release();
        }

        WNDCLASSW wc = {};
        wc.lpfnWndProc = MsgWndProc;
        wc.hInstance = g_hInst;
        wc.lpszClassName = L"PFlowTextServiceMsgWnd";
        RegisterClassW(&wc);
        _msgWnd = CreateWindowExW(0, L"PFlowTextServiceMsgWnd", L"", 0, 0, 0, 0, 0, HWND_MESSAGE, nullptr, g_hInst, this);

        _stopEvent = CreateEventW(nullptr, TRUE, FALSE, nullptr);
        _outEvent = CreateEventW(nullptr, TRUE, FALSE, nullptr);
        _pipeThread = CreateThread(nullptr, 0, PipeThreadProc, this, 0, nullptr);
        return S_OK;
    }

    void Cleanup() {
        if (_stopEvent) SetEvent(_stopEvent);
        EnterCriticalSection(&_cs);
        if (_pipe != INVALID_HANDLE_VALUE) {
            CancelIoEx(_pipe, nullptr);
        }
        LeaveCriticalSection(&_cs);
        if (_pipeThread) {
            WaitForSingleObject(_pipeThread, 2000);
            CloseHandle(_pipeThread);
            _pipeThread = nullptr;
        }
        if (_outEvent) { CloseHandle(_outEvent); _outEvent = nullptr; }
        if (_stopEvent) { CloseHandle(_stopEvent); _stopEvent = nullptr; }
        if (_msgWnd) { DestroyWindow(_msgWnd); _msgWnd = nullptr; }
        if (_comp && _compCtx) {
            ScheduleClearOnContext(_compCtx, true);
        }
        if (_comp) { _comp->Release(); _comp = nullptr; }
        if (_compCtx) { _compCtx->Release(); _compCtx = nullptr; }
        if (_tm) {
            if (_threadMgrSinkCookie != TF_INVALID_COOKIE) {
                ITfSource* src = nullptr;
                if (SUCCEEDED(_tm->QueryInterface(IID_ITfSource, (void**)&src)) && src) {
                    src->UnadviseSink(_threadMgrSinkCookie);
                    src->Release();
                }
                _threadMgrSinkCookie = TF_INVALID_COOKIE;
            }
            _tm->Release();
            _tm = nullptr;
        }
    }

    STDMETHODIMP Deactivate() override {
        Cleanup();
        return S_OK;
    }

    // ITfThreadMgrEventSink
    STDMETHODIMP OnInitDocumentMgr(ITfDocumentMgr*) override { return S_OK; }
    STDMETHODIMP OnUninitDocumentMgr(ITfDocumentMgr*) override { return S_OK; }
    STDMETHODIMP OnSetFocus(ITfDocumentMgr* pdimFocus, ITfDocumentMgr*) override {
        ITfContext* newCtx = nullptr;
        if (pdimFocus) pdimFocus->GetTop(&newCtx);
        if (_comp && _compCtx && _compCtx != newCtx) {
            ScheduleClearOnContext(_compCtx, false);
        }
        if (newCtx) newCtx->Release();
        ReportFocusForDoc(pdimFocus);
        return S_OK;
    }
    STDMETHODIMP OnPushContext(ITfContext*) override { return S_OK; }
    STDMETHODIMP OnPopContext(ITfContext*) override { return S_OK; }

    // ITfCompositionSink
    STDMETHODIMP OnCompositionTerminated(TfEditCookie ecWrite, ITfComposition* pComposition) override {
        bool leftover = false;
        if (pComposition) {
            ITfRange* range = nullptr;
            HRESULT hr = pComposition->GetRange(&range);
            if (SUCCEEDED(hr) && range) {
                if (_compCtx) ApplyDisplayAttr(ecWrite, _compCtx, range, false);
                hr = range->SetText(ecWrite, 0, L"", 0);
                if (FAILED(hr)) leftover = true;
                range->Release();
            } else {
                leftover = true;
            }
        }
        _lastTermLeftover = leftover;
        uint32_t flags = ACK_OK | (leftover ? ACK_LEFTOVER : ACK_CLEARED);
        SendTerminated(_activeToken, _lastSeq, flags);
        if (_comp) { _comp->Release(); _comp = nullptr; }
        if (_compCtx) { _compCtx->Release(); _compCtx = nullptr; }
        return S_OK;
    }
};

// Class factory and COM/TSF registration.

class PFlowClassFactory : public IClassFactory {
    LONG _ref = 1;
public:
    PFlowClassFactory() { InterlockedIncrement(&g_dllRefs); }
    ~PFlowClassFactory() { InterlockedDecrement(&g_dllRefs); }
    STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override {
        if (!ppv) return E_INVALIDARG;
        if (IsEqualIID(riid, IID_IUnknown) || IsEqualIID(riid, IID_IClassFactory)) {
            *ppv = static_cast<IClassFactory*>(this);
            AddRef();
            return S_OK;
        }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }
    STDMETHODIMP_(ULONG) AddRef() override { return InterlockedIncrement(&_ref); }
    STDMETHODIMP_(ULONG) Release() override {
        LONG r = InterlockedDecrement(&_ref);
        if (r == 0) delete this;
        return r;
    }
    STDMETHODIMP CreateInstance(IUnknown* pUnkOuter, REFIID riid, void** ppv) override {
        if (pUnkOuter) return CLASS_E_NOAGGREGATION;
        auto* tip = new (std::nothrow) PFlowTextService();
        if (!tip) return E_OUTOFMEMORY;
        HRESULT hr = tip->QueryInterface(riid, ppv);
        tip->Release();
        return hr;
    }
    STDMETHODIMP LockServer(BOOL fLock) override {
        if (fLock) InterlockedIncrement(&g_dllRefs);
        else InterlockedDecrement(&g_dllRefs);
        return S_OK;
    }
};

static const GUID kCategories[] = {
    GUID_TFCAT_TIP_SPEECH,
    PFLOW_TFCAT_IMMERSIVESUPPORT,
    PFLOW_TFCAT_SYSTRAYSUPPORT,
    PFLOW_TFCAT_UIELEMENTENABLED,
    PFLOW_TFCAT_INPUTMODECOMPARTMENT,
    GUID_TFCAT_DISPLAYATTRIBUTEPROVIDER,
};

static LONG WriteRegSz(HKEY root, const wchar_t* subkey, const wchar_t* name, const wchar_t* val) {
    HKEY hk = nullptr;
    LONG r = RegCreateKeyExW(root, subkey, 0, nullptr, 0, KEY_WRITE, nullptr, &hk, nullptr);
    if (r != ERROR_SUCCESS) return r;
    r = RegSetValueExW(hk, name, 0, REG_SZ, reinterpret_cast<const BYTE*>(val), (DWORD)((wcslen(val) + 1) * sizeof(wchar_t)));
    RegCloseKey(hk);
    return r;
}

static LONG WriteRegDword(HKEY root, const wchar_t* subkey, const wchar_t* name, DWORD val) {
    HKEY hk = nullptr;
    LONG r = RegCreateKeyExW(root, subkey, 0, nullptr, 0, KEY_WRITE, nullptr, &hk, nullptr);
    if (r != ERROR_SUCCESS) return r;
    r = RegSetValueExW(hk, name, 0, REG_DWORD, reinterpret_cast<const BYTE*>(&val), sizeof(DWORD));
    RegCloseKey(hk);
    return r;
}

BOOL WINAPI DllMain(HINSTANCE hInst, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) {
        g_hInst = hInst;
        DisableThreadLibraryCalls(hInst);
    }
    return TRUE;
}

STDAPI DllGetClassObject(REFCLSID rclsid, REFIID riid, LPVOID* ppv) {
    if (!IsEqualCLSID(rclsid, CLSID_PFlowTextService)) return CLASS_E_CLASSNOTAVAILABLE;
    auto* f = new (std::nothrow) PFlowClassFactory();
    if (!f) return E_OUTOFMEMORY;
    HRESULT hr = f->QueryInterface(riid, ppv);
    f->Release();
    return hr;
}

STDAPI DllCanUnloadNow() {
    return (g_dllRefs == 0) ? S_OK : S_FALSE;
}

STDAPI DllRegisterServer() {
    wchar_t dllPath[MAX_PATH] = {};
    if (GetModuleFileNameW(g_hInst, dllPath, MAX_PATH) == 0) return E_FAIL;

    std::wstring base = std::wstring(L"SOFTWARE\\Classes\\CLSID\\") + CLSID_PFlowTextService_STR;
    std::wstring inproc = base + L"\\InprocServer32";
    if (WriteRegSz(HKEY_LOCAL_MACHINE, base.c_str(), nullptr, L"pFlow Live Words") != ERROR_SUCCESS) return E_ACCESSDENIED;
    if (WriteRegSz(HKEY_LOCAL_MACHINE, inproc.c_str(), nullptr, dllPath) != ERROR_SUCCESS) return E_ACCESSDENIED;
    if (WriteRegSz(HKEY_LOCAL_MACHINE, inproc.c_str(), L"ThreadingModel", L"Apartment") != ERROR_SUCCESS) return E_ACCESSDENIED;

    HRESULT hrInit = CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);
    ITfInputProcessorProfileMgr* pm = nullptr;
    HRESULT hr = CoCreateInstance(CLSID_TF_InputProcessorProfiles, nullptr, CLSCTX_INPROC_SERVER,
                                  IID_ITfInputProcessorProfileMgr, (void**)&pm);
    if (SUCCEEDED(hr) && pm) {
        const wchar_t* desc = L"pFlow Live Words";
        // Register for all languages (0xFFFF) and en-US (0x0409) if 0xFFFF is not accepted.
        LANGID lang = 0xFFFF;
        hr = pm->RegisterProfile(CLSID_PFlowTextService, lang, GUID_PFlowSpeechProfile,
                                 desc, (ULONG)wcslen(desc), nullptr, 0, 0, nullptr, 0, TRUE, 0);
        if (FAILED(hr)) {
            lang = 0x0409;
            hr = pm->RegisterProfile(CLSID_PFlowTextService, lang, GUID_PFlowSpeechProfile,
                                     desc, (ULONG)wcslen(desc), nullptr, 0, 0, nullptr, 0, TRUE, 0);
        }
        if (SUCCEEDED(hr)) {
            wchar_t langHex[16];
            wsprintfW(langHex, L"0x%08x", (unsigned int)lang);
            std::wstring profKey = std::wstring(L"SOFTWARE\\Microsoft\\CTF\\TIP\\") + CLSID_PFlowTextService_STR +
                                   L"\\LanguageProfile\\" + langHex + L"\\" + GUID_PFlowSpeechProfile_STR;
            WriteRegDword(HKEY_LOCAL_MACHINE, profKey.c_str(), L"HiddenInSettingUI", 1);
        }
        pm->Release();
    }

    if (SUCCEEDED(hr)) {
        ITfCategoryMgr* cm = nullptr;
        hr = CoCreateInstance(CLSID_TF_CategoryMgr, nullptr, CLSCTX_INPROC_SERVER,
                              IID_ITfCategoryMgr, (void**)&cm);
        if (SUCCEEDED(hr) && cm) {
            for (const auto& cat : kCategories) {
                HRESULT cHr = cm->RegisterCategory(CLSID_PFlowTextService, cat, CLSID_PFlowTextService);
                if (FAILED(cHr)) { hr = cHr; break; }
            }
            cm->Release();
        }
    }

    if (SUCCEEDED(hrInit)) CoUninitialize();
    return hr;
}

STDAPI DllUnregisterServer() {
    HRESULT hrInit = CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);
    ITfInputProcessorProfileMgr* pm = nullptr;
    if (SUCCEEDED(CoCreateInstance(CLSID_TF_InputProcessorProfiles, nullptr, CLSCTX_INPROC_SERVER,
                                   IID_ITfInputProcessorProfileMgr, (void**)&pm)) && pm) {
        pm->UnregisterProfile(CLSID_PFlowTextService, 0xFFFF, GUID_PFlowSpeechProfile, 0);
        pm->UnregisterProfile(CLSID_PFlowTextService, 0x0409, GUID_PFlowSpeechProfile, 0);
        pm->Release();
    }
    ITfCategoryMgr* cm = nullptr;
    if (SUCCEEDED(CoCreateInstance(CLSID_TF_CategoryMgr, nullptr, CLSCTX_INPROC_SERVER,
                                   IID_ITfCategoryMgr, (void**)&cm)) && cm) {
        for (const auto& cat : kCategories) {
            cm->UnregisterCategory(CLSID_PFlowTextService, cat, CLSID_PFlowTextService);
        }
        cm->Release();
    }
    std::wstring clsidKey = std::wstring(L"SOFTWARE\\Classes\\CLSID\\") + CLSID_PFlowTextService_STR;
    std::wstring tipKey = std::wstring(L"SOFTWARE\\Microsoft\\CTF\\TIP\\") + CLSID_PFlowTextService_STR;
    RegDeleteTreeW(HKEY_LOCAL_MACHINE, clsidKey.c_str());
    RegDeleteTreeW(HKEY_LOCAL_MACHINE, tipKey.c_str());
    if (SUCCEEDED(hrInit)) CoUninitialize();
    return S_OK;
}
