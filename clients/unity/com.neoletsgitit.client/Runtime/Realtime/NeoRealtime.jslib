// Unity WebGL ↔ 실시간 브리지 (NeoWebGLRealtimeConnection.cs 의 DllImport("__Internal") 대상).
// 실제 SignalR 연결은 같은 패키지의 Plugins/WebGL/NeoRealtimeBridge.jspre (globalThis.NeoRealtimeBridge) 가 한다 —
// scripts/pack-unity.ps1 이 clients/packages/neo-unity-webgl 을 묶어 넣는다.
var NeoRealtimeLib = {
  $NeoRt: {
    str: function (s) {
      var size = lengthBytesUTF8(s) + 1;
      var ptr = _malloc(size);
      stringToUTF8(s, ptr, size);
      return ptr;
    },
    bridge: function () {
      var b = globalThis.NeoRealtimeBridge;
      if (!b) throw new Error("NeoRealtimeBridge 가 없습니다 — Plugins/WebGL/NeoRealtimeBridge.jspre 를 넣었는지 확인하세요 (scripts/pack-unity.ps1).");
      return b;
    },
  },

  NeoRt_SetCallbacks: function (onMessage, onState, onClosed, onToken, onCompleted) {
    NeoRt.bridge().setCallbacks({
      onMessage: function (handle, method, argsJson) {
        var m = NeoRt.str(method), a = NeoRt.str(argsJson);
        try { {{{ makeDynCall('viii', 'onMessage') }}}(handle, m, a); } finally { _free(m); _free(a); }
      },
      onState: function (handle, state) {
        {{{ makeDynCall('vii', 'onState') }}}(handle, state);
      },
      onClosed: function (handle, error) {
        var e = NeoRt.str(error);
        try { {{{ makeDynCall('vii', 'onClosed') }}}(handle, e); } finally { _free(e); }
      },
      onToken: function (handle, requestId) {
        {{{ makeDynCall('vii', 'onToken') }}}(handle, requestId);
      },
      onCompleted: function (requestId, status, resultJson, error) {
        var r = NeoRt.str(resultJson), e = NeoRt.str(error);
        try { {{{ makeDynCall('viiii', 'onCompleted') }}}(requestId, status, r, e); } finally { _free(r); _free(e); }
      },
    });
  },

  NeoRt_Create: function (url, optionsJson) {
    return NeoRt.bridge().create(UTF8ToString(url), UTF8ToString(optionsJson));
  },

  NeoRt_Start: function (handle, requestId) {
    NeoRt.bridge().start(handle, requestId);
  },

  NeoRt_Stop: function (handle, requestId) {
    NeoRt.bridge().stop(handle, requestId);
  },

  NeoRt_Invoke: function (handle, requestId, method, argsJson) {
    NeoRt.bridge().invoke(handle, requestId, UTF8ToString(method), UTF8ToString(argsJson));
  },

  NeoRt_Send: function (handle, requestId, method, argsJson) {
    NeoRt.bridge().send(handle, requestId, UTF8ToString(method), UTF8ToString(argsJson));
  },

  NeoRt_On: function (handle, method) {
    NeoRt.bridge().on(handle, UTF8ToString(method));
  },

  NeoRt_Off: function (handle, method) {
    NeoRt.bridge().off(handle, UTF8ToString(method));
  },

  NeoRt_ProvideToken: function (requestId, token) {
    NeoRt.bridge().provideToken(requestId, UTF8ToString(token));
  },

  // 문자열 반환: _malloc 버퍼를 돌려주면 IL2CPP 가 string 으로 바꾸고 해제한다
  NeoRt_ConnectionId: function (handle) {
    return NeoRt.str(NeoRt.bridge().connectionId(handle));
  },

  NeoRt_Dispose: function (handle) {
    NeoRt.bridge().dispose(handle);
  },
};

autoAddDeps(NeoRealtimeLib, "$NeoRt");
mergeInto(LibraryManager.library, NeoRealtimeLib);
