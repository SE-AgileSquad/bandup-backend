# Personal profile photos

An active signed-in account (User, Admin or SuperAdmin) manages only its own photo on the
main site. The owner comes exclusively from the validated session, never a request userId.
Photos remain private; there is no public route to look up another user's image.

| Method | Route | Request / result |
|---|---|---|
| POST | /api/profile/photo | multipart/form-data, file field; upload or replace; 200 PhotoDetails |
| GET | /api/profile/photo | image bytes; 404 if absent |
| DELETE | /api/profile/photo | JSON {}; remove association; 204, including already absent |

POST and DELETE require `X-Requested-With: bandup` and session cookies. POST is the scoped
multipart exception to the existing CSRF policy; let the browser create the boundary.
All responses are no-store. Image GET also sends X-Content-Type-Options: nosniff.
Anonymous and inactive accounts receive 401. Unknown per-user paths are not supported.

```javascript
const form = new FormData();
form.append('file', selectedFile);
const response = await fetch(`${apiBase}/api/profile/photo`, {
  method: 'POST', credentials: 'include',
  headers: { 'X-Requested-With': 'bandup' }, body: form
});
```

POST returns the following metadata, also exposed as `photo` in GET /api/profile and
GET /api/auth/me. Both return photo: null when absent. Existing name editing preserves photo.

```json
{
  "id": "019b0000-0000-7000-8000-000000000001",
  "url": "/api/profile/photo",
  "contentType": "image/png",
  "sizeBytes": 83240
}
```

The URL is relative to the API origin and always represents the CURRENT caller's photo.
For separate frontend/API origins, fetch it with credentials: include, create a blob URL,
and revoke that URL on replacement/unmount/sign-out. Refresh the avatar after upload/removal.
Do not share an avatar blob between accounts. No storage keys, secrets or signed provider URLs
are returned. sizeBytes is original upload size, not guaranteed download Content-Length.

Validation reuses the content-photo pipeline: JPEG/PNG/WebP only; max 5 MiB, max 10000 pixels
per side and 24 megapixels. Claimed MIME/filename are not trusted. Unsupported/corrupt headers
return 400 with errors.file; oversized multipart requests return 413. Cloudinary normalizes
images to at most 1600x1600 and strips profiles. Provider errors return safe 502
IMAGE_STORAGE_UNAVAILABLE. A 500 is not a successful upload.

Storage is the existing authenticated Cloudinary provider. A durable media reservation is
committed before upload; the user is locked and re-read only after upload, avoiding a
self-deadlock with the reservation's UploadedBy FK. Concurrent successful uploads serialize
at association save; the last committed photo becomes current. Failed upload/save leaves the
previous association intact. Failed/unreferenced reservations and replaced/removed files
are deleted by existing cleanup after one hour; referenced user photos are protected in both
candidate selection and locked recheck. Removal never deletes another user's photo.

## Migration and deployment

AddUserProfilePhoto adds nullable identity.users.photo_id, an index and a restrictive FK to
media.images. Existing users remain photo-less; no credentials or other account data changes.
The migration is generated but has not been applied to any real database.

Apply via the existing migration workflow before running the new code:

```powershell
dotnet run --project .\src\BandUp.Api -- --migrate
```

Deploy API AND Worker with this change so every running image-cleanup host recognizes user
photo references. Existing Cloudinary credentials are reused; no new storage credentials
are needed. Local verification may use artifacts/dotnet-sdk/dotnet.exe when the pinned SDK
is not installed globally; that SDK and build outputs are not committed.
