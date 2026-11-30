mergeInto(LibraryManager.library, {

  // sessionStorage is per tab and survives a reload, which is exactly the scope of a seat:
  // two tabs are two players, and reloading a tab is a reconnect.
  KC_SessionGet: function (keyPtr) {
    var value = null;
    try { value = window.sessionStorage.getItem(UTF8ToString(keyPtr)); } catch (e) {}
    if (value === null) return null;
    var size = lengthBytesUTF8(value) + 1;
    var buffer = _malloc(size);
    stringToUTF8(value, buffer, size);
    return buffer;
  },

  KC_SessionSet: function (keyPtr, valuePtr) {
    try { window.sessionStorage.setItem(UTF8ToString(keyPtr), UTF8ToString(valuePtr)); } catch (e) {}
  },

  KC_SessionRemove: function (keyPtr) {
    try { window.sessionStorage.removeItem(UTF8ToString(keyPtr)); } catch (e) {}
  },

  // Runs a frame after the click, still inside the browser's transient user activation window.
  KC_CopyText: function (textPtr) {
    var text = UTF8ToString(textPtr);
    try {
      if (navigator.clipboard && navigator.clipboard.writeText) {
        navigator.clipboard.writeText(text);
        return 1;
      }
    } catch (e) {}
    return 0;
  },

  // Puts ?room=CODE in the address bar without reloading, so the URL is the invite link.
  KC_SetRoomInUrl: function (codePtr) {
    try {
      var code = UTF8ToString(codePtr);
      var url = new URL(window.location.href);
      if (code) url.searchParams.set("room", code); else url.searchParams.delete("room");
      window.history.replaceState(null, "", url.toString());
    } catch (e) {}
  }
});
