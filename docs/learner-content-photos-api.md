# Content photos on the learner site

Images uploaded by admins are now included in the learner catalogs. No upload is performed
when reading a list: metadata comes from the existing database association, and the image
bytes are fetched separately from the API only when needed.

## JSON responses

The following responses include an optional `photo` object, or explicit `photo: null`:

- `GET /api/reading/passages`: each item.
- `GET /api/reading/passages/{passageId}`: passage details.
- `GET /api/lessons`: each item.
- `GET /api/lessons/{lessonId}`: lesson details.
- `GET /api/writing/prompts`: each item, alongside the existing id, title and promptText.

```json
{
  "photo": {
    "id": "019b0000-0000-7000-8000-000000000001",
    "url": "/api/reading/passages/019b0000-0000-7000-8000-000000000002/photo",
    "contentType": "image/png",
    "sizeBytes": 83240
  }
}
```

The returned URL is relative to the **API origin**, not the frontend origin. `sizeBytes` is
original upload size, not guaranteed download Content-Length after provider processing.
No Cloudinary storage key, provider credentials or signed delivery URL is returned.
Existing list filters, pagination, sorting and eligibility are unchanged. Metadata is
projected with the catalog query, without per-item image downloads or per-item database calls.

## Read image bytes

All three GET routes require a valid session for an active account, including ordinary Users:

| Content | Route |
|---|---|
| Passage | `/api/reading/passages/{passageId}/photo` |
| Lesson | `/api/lessons/{lessonId}/photo` |
| Writing prompt | `/api/writing/prompts/{promptId}/photo` |

Only Published content is readable. Writing also uses the existing submission eligibility
rule (minWords 100 and maxWords 350). Draft, Archived, ineligible Writing, missing owner and
missing photo all return 404 without contacting storage. Anonymous/inactive sessions return
401. Cloudinary/configuration/network errors return safe 502 `IMAGE_STORAGE_UNAVAILABLE`.
Every photo response, including errors, has `Cache-Control: private, no-store` and
`X-Content-Type-Options: nosniff`. A successful response contains JPEG, PNG or WebP bytes.

The backend checks content eligibility before signing and downloading the authenticated
Cloudinary object. These are read-only learner routes; upload, replacement and deletion
remain available only through the existing Admin/SuperAdmin endpoints.

## Frontend integration

For different frontend and API origins, send credentials and display the response as a blob:

```javascript
async function loadPhoto(photo, apiBase) {
  if (!photo) return null;
  const response = await fetch(new URL(photo.url, apiBase), {
    credentials: 'include',
  });
  if (!response.ok) throw new Error(`Photo request failed: ${response.status}`);
  return URL.createObjectURL(await response.blob());
}
// Set the returned blob URL as the image src.
// Call URL.revokeObjectURL(blobUrl) on replacement/unmount.
```

Use the learner `photo.url`, not the `/api/admin/.../photo` URL. The latter remains forbidden
for ordinary users. Show a fallback icon when photo is null; handle failed downloads without
blocking the content card. Photo GET does not need X-Requested-With or a JSON body.

Historical Writing submission `promptSnapshot` retains its existing immutable text contract;
it does not gain a live image reference. This feature changes the current content catalogs
and existing Reading/Lesson detail responses, not submission snapshots.

## Deployment

No migration or database update is required: existing `photo_id` associations and `media.images`
are reused. Existing admin-uploaded images work without re-upload after content publication.
The deployed API still needs the existing Cloudinary configuration and outbound access; adding
metadata does not supply missing provider credentials. See [admin photo setup](admin-content-photos-api.md).
