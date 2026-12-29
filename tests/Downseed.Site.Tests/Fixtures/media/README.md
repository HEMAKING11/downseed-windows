# Art served from disk

`site-server.py` answers any `/wp-content/...` image from this folder when the file is here, and falls back to a
generated stand-in when it is not (`../posters/README.md` says why the stand-ins exist).

No third-party image is stored in this repository. The one film page the saved answers carry needs its own poster for
a still of the film page to show the film rather than a stand-in, so the workflow fetches that poster at run time into
`uploads/2026/11/` and the harness serves it from there. When the fetch fails - the runner is not guaranteed a route to
the site - the harness answers with a stand-in and the still says so. Nothing in a run depends on the fetch.

The bytes are written at the `.webp` address the saved page names: the harness answers every image as `image/jpeg`, so
the fetch saves JPEG bytes at that address rather than a WebP no Windows machine here can decode.
