# TODO — chord

Uygulamanın açık işleri, tek sayfa. Faz geçmişi `chord_roadmap.md`'de. Sunucu, deploy, imaj ve
sır işleri bu repoda değil, ayrı ve özel altyapı dokümanlarında durur (bu repo public).

Kurallar: her satır tek iş, yanında açıldığı tarih. Biten satır silinir; commit mesajı yeter.

## Sırada

- **Yeni avatar tarayıcıda görünmüyor** (9 Ara 2026) — `UploadController` her avatarı aynı nesneye
  yazıyor (`avatars/{userId}.webp`), `AvatarUrl` hiç değişmiyor; yanıtta `Cache-Control` olmadığı için
  tarayıcı eskisini önbellekten gösteriyor. Kayıtta URL'e sürüm eki (`?v=<zaman>`) ya da her yüklemede
  yeni nesne adı. Sunucu ikonu da aynı (`guilds/{guildId}/icon.webp`). Sunucudaki nesne doğru
  güncelleniyor (doğrulandı). Avatar modalının kendi sorunları ayrı.
- **Kanal okundu isteği 404** (8 Ara 2026) — frontend `POST /api/channels/{id}/mark-read` çağırıyor
  (`frontend/src/lib/api/messages.ts`), backend rotası `/api/channels/{id}/messages/mark-read`
  (`MessagesController`); kanal okunmamış sayacı sunucuda güncellenmiyor olabilir (doğrulanmadı).
  DM'lerin `/dms/{id}/mark-read` rotası eşleşiyor.
- **`GuildMemberDto.Role` hiç doldurulmuyor** (6 Kas 2026) — `GuildMember`'da karşılığı yok, API üye
  rolünü hep boş döndürüyor; AutoMapper'dan kalma, Mapperly'ye geçişte bilerek boş bırakıldı.
- **README'ye kısa demo videosu/GIF** (21 Eki 2026) — canlı demo kapanırsa bağlantı yine bir şey göstersin.
