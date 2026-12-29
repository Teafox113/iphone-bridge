// All QR processing is local. Never navigate to a scanned URL or open a camera before a click.
(() => {
  'use strict';
  function draw(canvas, text) {
    if (!/^[\x20-\x7e]{1,2300}$/.test(text)) throw new Error('請改用複製配對碼。');
    const qr = window.qrcode(0, text.length < 1100 ? 'M' : 'L');
    qr.addData(text, 'Byte');
    qr.make();
    const n = qr.getModuleCount();
    const scale = Math.max(5, Math.floor(720 / (n + 8)));
    canvas.width = canvas.height = (n + 8) * scale;
    const context = canvas.getContext('2d');
    context.fillStyle = 'white';
    context.fillRect(0, 0, canvas.width, canvas.height);
    context.fillStyle = '#080d18';
    for (let y = 0; y < n; y++) for (let x = 0; x < n; x++) {
      if (qr.isDark(y, x)) context.fillRect((4 + x) * scale, (4 + y) * scale, scale, scale);
    }
    canvas.style.imageRendering = 'pixelated';
  }

  function read(source, width, height) {
    if (!width || !height) return;
    const scale = Math.min(1, 1280 / Math.max(width, height));
    const canvas = document.createElement('canvas');
    canvas.width = Math.round(width * scale);
    canvas.height = Math.round(height * scale);
    const ctx = canvas.getContext('2d', {willReadFrequently:true});
    ctx.drawImage(source, 0, 0, canvas.width, canvas.height);
    const pixels = ctx.getImageData(0, 0, canvas.width, canvas.height);
    return window.jsQR(pixels.data, pixels.width, pixels.height, {inversionAttempts:'dontInvert'})?.data;
  }

  function scan() {
    return new Promise(resolve => {
      const box = document.createElement('dialog');
      box.setAttribute('aria-label', '掃描另一台裝置的配對碼');
      box.style.cssText = 'margin:auto;width:min(94vw,430px);max-height:94dvh;box-sizing:border-box;padding:22px;border:none;border-radius:20px;font:inherit;background:#f5f8ff;color:#152749;box-shadow:0 12px 80px #0e295b44';
      box.innerHTML = '<div style="display:flex;align-items:center;justify-content:space-between;gap:1em">' +
        '<strong>掃描另一台裝置的 QR Code</strong><button type="button" style="padding:10px;color:#20449b;background:none;min-width:58px">取消</button></div>' +
        '<video muted playsinline style="width:100%;max-height:48dvh;border-radius:12px;object-fit:contain;background:#13213c;margin:10px 0"></video>' +
        '<p role="status" style="font-size:14px;line-height:1.65;margin:0 0 14px;color:#35486b">請允許使用相機，讓 QR Code 完整入鏡。</p>' +
        '<input type="file" accept="image/*" hidden><button type="button" style="width:100%;padding:12px;background:#205adc;color:white;border-radius:12px">從圖片讀取</button>';
      const video = box.querySelector('video');
      const status = box.querySelector('p');
      const picker = box.querySelector('input');
      let finished = false, timer, media;
      function finish(value) {
        if (finished) return;
        finished = true;
        clearTimeout(timer);
        media?.getTracks().forEach(track => track.stop());
        video.srcObject = null;
        window.removeEventListener('pagehide', cancel);
        box.close();
        box.remove();
        resolve(value);
      }
      function cancel() { finish(null); }
      box.addEventListener('cancel', cancel);
      box.querySelector('button').onclick = cancel;
      box.querySelector('button:last-child').onclick = () => picker.click();
      picker.onchange = async () => {
        const file = picker.files[0];
        if (!file) return;
        picker.value = '';
        if (file.size > 24 * 1024 * 1024) { status.textContent = '圖片過大，請改用 QR 截圖。'; return; }
        const url = URL.createObjectURL(file);
        try {
          const image = new Image();
          image.src = url;
          await image.decode();
          const text = read(image, image.naturalWidth, image.naturalHeight);
          if (text) return finish(text);
          status.textContent = '找不到 QR Code，請用更清晰的截圖，或取消後改貼配對碼。';
        } catch { status.textContent = '圖片讀取失敗，請改用 PNG 或 JPEG。'; }
        finally { URL.revokeObjectURL(url); }
      };
      function frame() {
        if (finished) return;
        if (!document.hidden && video.readyState >= 2) {
          try {
            const text = read(video, video.videoWidth, video.videoHeight);
            if (text) return finish(text);
          } catch { status.textContent = '請改用截圖或複製配對碼。'; }
        }
        timer = setTimeout(frame, 240);
      }
      document.body.append(box);
      box.showModal();
      window.addEventListener('pagehide', cancel);
      function fallback() {
        media?.getTracks().forEach(track => track.stop());
        video.hidden = true;
        status.textContent = '目前無法使用相機。可選擇 QR 截圖，或取消後直接貼上配對碼。';
      }
      if (!navigator.mediaDevices?.getUserMedia) return fallback();
      navigator.mediaDevices.getUserMedia({video:{ facingMode:{ideal:'environment'}, width:{ideal:1280} }, audio:false})
        .then(async stream => {
          if (finished) return stream.getTracks().forEach(track => track.stop());
          media = video.srcObject = stream;
          await video.play();
          frame();
        }).catch(fallback);
    });
  }

  window.BridgeQR = Object.freeze({draw, scan});
})();
