// Unity WebGL ↔ 월드 전송 브리지 (NeoWebGLWorldTransport.cs 의 DllImport("__Internal") 대상).
// 브라우저 WebSocket 을 그대로 쓴다 — 실시간 브리지와 달리 JS 묶음(jspre)이 필요 없다.
// 받은 바이너리 메시지는 wasm 힙에 복사해 C# 콜백에 넘기고 바로 해제한다 (C# 이 동기로 복사한다).
var NeoWorldSocketLib = {
  $NeoWs: {
    sockets: {},
    next: 1,
    onOpen: 0,
    onMessage: 0,
    onClose: 0,
  },

  NeoWs_SetCallbacks: function (onOpen, onMessage, onClose) {
    NeoWs.onOpen = onOpen;
    NeoWs.onMessage = onMessage;
    NeoWs.onClose = onClose;
  },

  // 연결을 시작하고 번호를 돌려준다. 열리면 onOpen(handle), 닫히면(열리기 전 실패 포함) onClose(handle, code, reason) 한 번
  NeoWs_Connect: function (urlPtr) {
    var handle = NeoWs.next++;
    var url = UTF8ToString(urlPtr);
    var closed = false;
    var close = function (code, reason) {
      if (closed) return;
      closed = true;
      delete NeoWs.sockets[handle];
      var size = lengthBytesUTF8(reason) + 1;
      var ptr = _malloc(size);
      stringToUTF8(reason, ptr, size);
      try { {{{ makeDynCall('viii', 'NeoWs.onClose') }}}(handle, code, ptr); } finally { _free(ptr); }
    };
    var socket;
    try {
      socket = new WebSocket(url);
    } catch (e) {
      // 잘못된 주소 — 호출 중에 콜백하지 않도록 다음 틱에
      setTimeout(function () { close(1006, String(e && e.message || e)); }, 0);
      return handle;
    }
    socket.binaryType = "arraybuffer";
    socket.onopen = function () {
      {{{ makeDynCall('vi', 'NeoWs.onOpen') }}}(handle);
    };
    socket.onmessage = function (ev) {
      if (!(ev.data instanceof ArrayBuffer)) return; // 월드 프로토콜은 바이너리만
      var bytes = new Uint8Array(ev.data);
      var ptr = _malloc(bytes.length);
      HEAPU8.set(bytes, ptr);
      try { {{{ makeDynCall('viii', 'NeoWs.onMessage') }}}(handle, ptr, bytes.length); } finally { _free(ptr); }
    };
    socket.onerror = function () {
      // 브라우저는 오류 뒤에 onclose 를 부른다 — 거기서 한 번만 알린다
    };
    socket.onclose = function (ev) {
      close(ev.code, ev.reason || (ev.wasClean ? "" : "connection failed"));
    };
    NeoWs.sockets[handle] = socket;
    return handle;
  },

  // 보낸 바이트 수 (열려 있지 않으면 -1). 힙을 그대로 보내지 않고 복사한다 (send 는 나중에 읽을 수 있다)
  NeoWs_Send: function (handle, dataPtr, offset, length) {
    var socket = NeoWs.sockets[handle];
    if (!socket || socket.readyState !== 1) return -1;
    socket.send(HEAPU8.slice(dataPtr + offset, dataPtr + offset + length));
    return length;
  },

  // 보내려고 쌓인 바이트 (WebSocket.bufferedAmount)
  NeoWs_Buffered: function (handle) {
    var socket = NeoWs.sockets[handle];
    return socket ? socket.bufferedAmount : 0;
  },

  NeoWs_Close: function (handle) {
    var socket = NeoWs.sockets[handle];
    if (!socket) return;
    try { socket.close(1000, ""); } catch (e) { }
  },
};

autoAddDeps(NeoWorldSocketLib, "$NeoWs");
mergeInto(LibraryManager.library, NeoWorldSocketLib);
