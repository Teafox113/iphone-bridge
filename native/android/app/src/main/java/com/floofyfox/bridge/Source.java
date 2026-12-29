package com.floofyfox.bridge;

import android.content.ContentResolver;
import android.database.Cursor;
import android.net.Uri;
import android.provider.DocumentsContract.Document;

import java.io.IOException;
import java.io.InputStream;
import java.util.UUID;

/** Metadata and a stable transfer ID for one user-selected document. No full file copy. */
final class Source {
    final Uri uri;
    final String id = UUID.randomUUID().toString().replace("-", "");
    final String name;
    final long size;
    final long modified;

    Source(ContentResolver resolver, Uri uri) {
        if (!ContentResolver.SCHEME_CONTENT.equals(uri.getScheme())) {
            throw new IllegalArgumentException("請透過系統檔案選擇器選取檔案。");
        }
        this.uri = uri;
        String[] columns = { Document.COLUMN_DISPLAY_NAME, Document.COLUMN_SIZE, Document.COLUMN_LAST_MODIFIED };
        try (Cursor data = resolver.query(uri, columns, null, null, null)) {
            if (data == null || !data.moveToFirst()) throw new IllegalArgumentException("無法讀取檔案資訊。");
            int time = data.getColumnIndex(Document.COLUMN_LAST_MODIFIED);
            int length = data.getColumnIndexOrThrow(Document.COLUMN_SIZE);
            name = data.getString(data.getColumnIndexOrThrow(Document.COLUMN_DISPLAY_NAME));
            size = data.isNull(length) ? -1 : data.getLong(length);
            modified = time < 0 || data.isNull(time) ? 0 : data.getLong(time);
        }
        if (name == null || name.isEmpty() || name.length() > 255 || name.matches("(?s).*\\p{Cntrl}.*"))
            throw new IllegalArgumentException("檔名無效，請重新命名後再選取。");
        if (size < 0) throw new IllegalArgumentException("無法取得大小，請先將檔案下載到手機。");
        if (size > (64L << 30)) throw new IllegalArgumentException("單一檔案不能超過 64 GiB。");
    }

    InputStream open(ContentResolver resolver, long offset) throws IOException {
        Source check = new Source(resolver, uri);
        if (!check.name.equals(name) || check.size != size || check.modified != modified) {
            throw new IllegalArgumentException("原始檔案已變更，請取消這批並重新選取。");
        }
        InputStream stream = resolver.openInputStream(uri);
        if (stream == null) throw new IOException();
        try {
            // Some document providers expose a non-seekable pipe.
            while (offset > 0) {
                if (Thread.currentThread().isInterrupted()) throw new IOException();
                long skipped = stream.skip(offset);
                if (skipped > 0) offset -= skipped;
                else if (stream.read() == -1) throw new IOException();
                else offset--;
            }
            return stream;
        } catch (IOException | RuntimeException e) {
            stream.close();
            throw e;
        }
    }
}
