    const match = location.pathname.match(/\/generated\/(\d+|[a-z0-9]{12,24}|unlisted)\/?$/i);
    const params = new URLSearchParams(location.search);
    const fileId = params.get('f') || '';
    const imageUrl = params.get('u') || '';
    const expiry = Number(params.get('e'));
    const routeId = match?.[1] || '';
    const isLegacyNumber = /^\d+$/.test(routeId) && Number.isSafeInteger(Number(routeId)) && Number(routeId) > 0;
    const isOpaqueId = /^[a-z0-9]{12,24}$/i.test(routeId);
    const validRouteId = isLegacyNumber || isOpaqueId || routeId === 'unlisted';
    const validId = /^[A-Za-z0-9]{11}$/.test(fileId);
    let validPixelVaultUrl = false;
    try {
      const parsed = new URL(imageUrl);
      validPixelVaultUrl = parsed.protocol === 'https:' &&
        parsed.hostname === 'img.pixelvault.dev' &&
        /^\/anonymous\/anon_[A-Za-z0-9_-]+(?:\.(?:png|jpe?g|gif|webp|avif))?$/i.test(parsed.pathname);
    } catch {}
    const preview = document.getElementById('preview');
    preview.addEventListener('error', () => {
      document.getElementById('valid').hidden = true;
      document.getElementById('invalid').hidden = false;
      document.getElementById('error-title').textContent = 'Хост изображения недоступен';
      document.getElementById('error-text').textContent =
        'Ссылка на 3rad открылась, но внешний хост не отдал файл. Создайте новую ссылку: браузер проверяет изображение и переключается на резервное хранилище, если CDN не отвечает.';
    });

    const validStorage = validPixelVaultUrl || validId;
    const expired = Number.isFinite(expiry) && expiry > 0 && Date.now() >= expiry;
    if (match && validRouteId && validStorage && !expired) {
      document.getElementById('valid').hidden = false;
      document.getElementById('title').textContent = isLegacyNumber ? 'Изображение #' + routeId : 'Изображение';
      document.getElementById('expiry').textContent = expiry
        ? 'Ссылка действует до ' + new Date(expiry).toLocaleString()
        : 'Временная ссылка';
      const safeImageUrl = validPixelVaultUrl
        ? (() => {
            const parsed = new URL(imageUrl);
            // Reconstruct from a fixed origin and a strictly validated anonymous asset path.
            if (parsed.protocol !== 'https:' || parsed.hostname !== 'img.pixelvault.dev' ||
                parsed.port || parsed.username || parsed.password || parsed.search || parsed.hash)
              return null;
            const asset = parsed.pathname.match(/^\/anonymous\/(anon_[A-Za-z0-9_-]+)(\.(?:png|jpe?g|gif|webp|avif))?$/i);
            if (!asset) return null;
            const extension = asset[2] ? asset[2].toLowerCase() : '';
            return new URL('/anonymous/' + encodeURIComponent(asset[1]) + extension,
              'https://img.pixelvault.dev/').href;
          })()
        : validId
          ? new URL(encodeURIComponent(fileId) + '/preview', 'https://tempfile.org/').href
          : null;
      if (safeImageUrl) {
        document.getElementById('preview').src = safeImageUrl;
        const downloadUrl = validPixelVaultUrl
          ? safeImageUrl
          : new URL(encodeURIComponent(fileId) + '/', 'https://tempfile.org/').href;
        const download = document.getElementById('download');
        download.href = downloadUrl;
        download.rel = 'noopener noreferrer';
        download.referrerPolicy = 'no-referrer';
      } else {
        document.getElementById('valid').hidden = true;
        document.getElementById('invalid').hidden = false;
        document.getElementById('error-title').textContent = 'Некорректная ссылка';
        document.getElementById('error-text').textContent = 'Адрес изображения не прошёл проверку безопасности.';
      }
    } else {
      document.getElementById('invalid').hidden = false;
      if (expired) {
        document.getElementById('error-title').textContent = 'Срок хранения истёк';
        document.getElementById('error-text').textContent = 'Изображение автоматически удаляется после окончания срока хранения.';
      } else if (!match) {
        document.getElementById('error-title').textContent = 'Страница не найдена';
        document.getElementById('error-text').textContent = 'Проверьте адрес ссылки.';
      }
    }
