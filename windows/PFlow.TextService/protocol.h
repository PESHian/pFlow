#pragma once
#ifndef UNICODE
#define UNICODE
#endif
#ifndef _UNICODE
#define _UNICODE
#endif
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <msctf.h>
#include <inputscope.h>
#include <stdint.h>

#ifndef TF_CLIENTID_NULL
#define TF_CLIENTID_NULL ((TfClientId)0)
#endif
#ifndef TF_INVALID_GUIDATOM
#define TF_INVALID_GUIDATOM ((TfGuidAtom)0)
#endif

// MinGW msctf.h omits ITfTextInputProcessorEx and ITfDisplayAttributeProvider.
static const IID PFLOW_IID_ITfTextInputProcessorEx = {
    0x6e4e2102, 0xf9cd, 0x433d, { 0xb4, 0x96, 0x30, 0x3c, 0xe0, 0x3a, 0x65, 0x07 }
};
struct PFlow_ITfTextInputProcessorEx : public ITfTextInputProcessor {
    virtual HRESULT STDMETHODCALLTYPE ActivateEx(ITfThreadMgr* ptim, TfClientId tid, DWORD dwFlags) = 0;
};

static const IID PFLOW_IID_ITfDisplayAttributeProvider = {
    0xfee47777, 0x163c, 0x4769, { 0x99, 0x6a, 0x6e, 0x9c, 0x50, 0xad, 0x8f, 0x54 }
};
struct PFlow_ITfDisplayAttributeProvider : public IUnknown {
    virtual HRESULT STDMETHODCALLTYPE EnumDisplayAttributeInfo(IEnumTfDisplayAttributeInfo** ppEnum) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetDisplayAttributeInfo(REFGUID guid, ITfDisplayAttributeInfo** ppInfo) = 0;
};

// Production GUIDs for pFlow Windows Text Service.
static const CLSID CLSID_PFlowTextService = {
    0x6b7e52c4, 0x3d1a, 0x4a8f, { 0x9c, 0x22, 0x8f, 0x01, 0xb4, 0xd7, 0xa1, 0x01 }
};
static const wchar_t* CLSID_PFlowTextService_STR = L"{6B7E52C4-3D1A-4A8F-9C22-8F01B4D7A101}";

// GUID_PFlowSpeechProfile = {6B7E52C4-3D1A-4A8F-9C22-8F01B4D7A102}
static const GUID GUID_PFlowSpeechProfile = {
    0x6b7e52c4, 0x3d1a, 0x4a8f, { 0x9c, 0x22, 0x8f, 0x01, 0xb4, 0xd7, 0xa1, 0x02 }
};
static const wchar_t* GUID_PFlowSpeechProfile_STR = L"{6B7E52C4-3D1A-4A8F-9C22-8F01B4D7A102}";

// GUID_PFlowComposingAttr = {6B7E52C4-3D1A-4A8F-9C22-8F01B4D7A103}
static const GUID GUID_PFlowComposingAttr = {
    0x6b7e52c4, 0x3d1a, 0x4a8f, { 0x9c, 0x22, 0x8f, 0x01, 0xb4, 0xd7, 0xa1, 0x03 }
};

// Standard Windows 8/10/11 TSF capability category GUIDs
static const GUID PFLOW_TFCAT_IMMERSIVESUPPORT = {
    0x13a016df, 0x560b, 0x46cd, { 0x94, 0x7a, 0x4c, 0x3a, 0xf1, 0xe0, 0xe3, 0x5d }
};
static const GUID PFLOW_TFCAT_SYSTRAYSUPPORT = {
    0x25504fb4, 0x7bab, 0x4bc1, { 0x9c, 0x69, 0xcf, 0x81, 0x89, 0x0f, 0x0e, 0xf5 }
};
static const GUID PFLOW_TFCAT_UIELEMENTENABLED = {
    0x49d2f9ce, 0x1f5e, 0x11d7, { 0xa6, 0xd3, 0x00, 0x06, 0x5b, 0x84, 0x43, 0x5c }
};
static const GUID PFLOW_TFCAT_INPUTMODECOMPARTMENT = {
    0xccf05dd7, 0x4a87, 0x11d7, { 0xa6, 0xe2, 0x00, 0x06, 0x5b, 0x84, 0x43, 0x5c }
};
static const GUID PFLOW_GUID_PROP_INPUTSCOPE = {
    0x1713dd5a, 0x68e7, 0x4a5b, { 0x9a, 0xf6, 0x59, 0x2a, 0x59, 0x5c, 0x77, 0x8d }
};
static const IID PFLOW_IID_ITfInputScope = {
    0xfde1eaee, 0x6924, 0x4cdf, { 0x91, 0xe7, 0xda, 0x38, 0xcf, 0xf5, 0x55, 0x9d }
};

// Wire frame: uint32 bodyBytes (4..8192) + uint16 version (1) + uint16 type + payload.
static const uint16_t PFLOW_TS_PROTO_VERSION = 1;
static const uint32_t PFLOW_TS_MAX_FRAME = 8192;

enum PFlowMsgType : uint16_t {
    MSG_FOCUS      = 1,  // TIP -> pFlow: [u64 hwnd][u32 pid][u32 flags][u32 contextId]
    MSG_ACK        = 2,  // TIP -> pFlow: [u64 token][u32 seq][u32 ackFlags][u32 charCount]
    MSG_TERMINATED = 3,  // TIP -> pFlow: [u64 token][u32 seq][u32 ackFlags]
    MSG_MARK       = 10, // pFlow -> TIP: [u64 token][u32 seq][u16 utf8Len][utf8 bytes]
    MSG_CLEAR      = 11, // pFlow -> TIP: [u64 token][u32 seq]
    MSG_QUERY      = 12, // pFlow -> TIP: [u64 reqId]
};

enum PFlowFocusFlags : uint32_t {
    FOCUS_HAS_DOC      = 1u << 0,
    FOCUS_HAS_CTX      = 1u << 1,
    FOCUS_CAN_COMPOSE  = 1u << 2,
    FOCUS_IS_PASSWORD  = 1u << 3,
    FOCUS_HAS_SEL      = 1u << 4,
    FOCUS_OTHER_COMP   = 1u << 5,
    FOCUS_READONLY     = 1u << 6,
    FOCUS_FROM_QUERY   = 1u << 7,
    FOCUS_ON_CONNECT   = 1u << 8,
};

enum PFlowAckFlags : uint32_t {
    ACK_OK        = 1u << 0,
    ACK_COMPOSING = 1u << 1,
    ACK_CLEARED   = 1u << 2,
    ACK_LEFTOVER  = 1u << 3,
};
