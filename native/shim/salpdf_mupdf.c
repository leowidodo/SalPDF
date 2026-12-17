// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later
//
// salpdf_mupdf: the thin C layer between SalPDF (.NET, LibraryImport) and the MuPDF C API (AGPL-3.0).
// See docs/adr/0001-pdf-engine.md.
//
// Threading model: every document owns an independent fz_context created WITHOUT locks and WITHOUT cloning, so
// documents on different threads share no MuPDF state. A document (and its context) must be used by one thread at a
// time; the managed side holds a lock per document. Pages from another document are imported through a PDF snapshot
// of the source that is reopened inside the destination's context (cached per source key).
//
// Conventions: functions return SAL_OK (0) / SAL_ERROR (1) / SAL_PASSWORD (2) unless documented otherwise; on error
// salpdf_last_error() describes the failure. Strings are UTF-8. Coordinates are MuPDF page space (points, origin top-left,
// /Rotate applied).
//
// Page record stream returned by salpdf_stext (native-endian, 4-byte fields):
//   font   : 4, index, style, nameLength, utf8 name bytes (padded to 4)  -- emitted before first use
//   block  : 1, x0, y0, x1, y1                                            -- text block
//   line   : 2, x0, y0, x1, y1
//   char   : 3, codepoint, x0, y0, x1, y1, size, argb, fontIndex, flags, baselineY
//   origin : 7, originX  -- after a char whose pen position is not at x0 (slanted or turned text)
//   image  : 5, x0, y0, x1, y1, pixelWidth, pixelHeight                  -- with FZ_STEXT_PRESERVE_IMAGES
//   vector : 6, x0, y0, x1, y1, flags, argb                              -- with FZ_STEXT_COLLECT_VECTORS
// salpdf_ocr returns the same stream for the text Tesseract recognised in the rendered page.

#include <mupdf/fitz.h>
#include <mupdf/pdf.h>
#include <math.h>
#include <string.h>
#ifdef _WIN32
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#else
#include <pthread.h>
#endif

#if defined(_WIN32)
#define SAL_API __declspec(dllexport)
#else
#define SAL_API __attribute__((visibility("default")))
#endif

#define SAL_STORE_SIZE (64u << 20)
#define SAL_MAX_FONTS 256

enum { SAL_OK = 0, SAL_ERROR = 1, SAL_PASSWORD = 2, SAL_NOT_PDF = 3, SAL_NO_FONT = 4, SAL_CANCELLED = 5 };
/* Called after each step of a long operation (salpdf_save_as_pdf); nonzero stops it (SAL_CANCELLED). */
typedef int (*sal_progress_fn)(void *user, int done, int total);
enum { SAL_STYLE_BOLD = 1, SAL_STYLE_ITALIC = 2, SAL_STYLE_MONO = 4, SAL_STYLE_SERIF = 8 };

typedef struct sal_doc
{
	fz_context *ctx;
	fz_document *doc;
	pdf_document *pdf; /* NULL for non-PDF documents (images, ...) */
	/* import cache (pages from another document) */
	unsigned long long import_key;
	int import_baked; /* import_doc has its form fields in its pages (SAL_ANNOTS_VISIBLE) */
	pdf_document *import_doc;
	pdf_graft_map *import_map;
	/* set by salpdf_abort (any thread) to stop a running OCR */
	volatile int abort;
	/* progress/abort of a running salpdf_render; salpdf_abort sets its abort flag */
	fz_cookie cookie;
	char error[512];
} sal_doc;

static void sal_set_error(sal_doc *d, const char *message)
{
	fz_strlcpy(d->error, message ? message : "unknown error", sizeof d->error);
}

static int sal_fail(sal_doc *d)
{
	sal_set_error(d, fz_caught_message(d->ctx));
	return SAL_ERROR;
}

static int sal_require_pdf(sal_doc *d)
{
	if (d->pdf) return 1;
	sal_set_error(d, "operation needs a PDF document");
	return 0;
}

/* ------------------------------------------------------------------------------------------------------------------ */
/* lifetime                                                                                                           */

SAL_API const char *salpdf_version(void)
{
	return FZ_VERSION;
}

SAL_API const char *salpdf_last_error(sal_doc *d)
{
	return d ? d->error : "";
}

static sal_doc *sal_new(fz_context *ctx)
{
	sal_doc *d = fz_malloc_struct(ctx, sal_doc);
	d->ctx = ctx;
	return d;
}

static void sal_drop_import(sal_doc *d)
{
	pdf_drop_graft_map(d->ctx, d->import_map);
	pdf_drop_document(d->ctx, d->import_doc);
	d->import_map = NULL;
	d->import_doc = NULL;
	d->import_key = 0;
}

static void sal_free(sal_doc *d)
{
	fz_context *ctx = d->ctx;
	sal_drop_import(d);
	fz_drop_document(ctx, d->doc);
	fz_free(ctx, d);
	fz_drop_context(ctx);
}

/* Every document has a context of its own, used by one thread at a time, so MuPDF needs no locks: except that its
   HarfBuzz glue keeps the context that shapes text in a process-wide variable (fz_hb_lock in harfbuzz.c), guarded by
   FZ_LOCK_FREETYPE. Two documents laying text out at once (text boxes, e-books) would overwrite each other's and crash.
   So that one lock is shared by every context; the others stay no-ops. */
#ifdef _WIN32
static SRWLOCK sal_text_lock = SRWLOCK_INIT;
static void sal_lock(void *user, int lock) { (void)user; if (lock == FZ_LOCK_FREETYPE) AcquireSRWLockExclusive(&sal_text_lock); }
static void sal_unlock(void *user, int lock) { (void)user; if (lock == FZ_LOCK_FREETYPE) ReleaseSRWLockExclusive(&sal_text_lock); }
#else
static pthread_mutex_t sal_text_lock = PTHREAD_MUTEX_INITIALIZER;
static void sal_lock(void *user, int lock) { (void)user; if (lock == FZ_LOCK_FREETYPE) pthread_mutex_lock(&sal_text_lock); }
static void sal_unlock(void *user, int lock) { (void)user; if (lock == FZ_LOCK_FREETYPE) pthread_mutex_unlock(&sal_text_lock); }
#endif
static const fz_locks_context sal_locks = { NULL, sal_lock, sal_unlock };

static fz_context *sal_new_context(char *error, int error_length)
{
	fz_context *ctx = fz_new_context(NULL, &sal_locks, SAL_STORE_SIZE);
	if (!ctx)
	{
		if (error && error_length > 0) fz_strlcpy(error, "cannot create MuPDF context", error_length);
		return NULL;
	}
	fz_try(ctx)
		fz_register_document_handlers(ctx);
	fz_catch(ctx)
	{
		if (error && error_length > 0) fz_strlcpy(error, fz_caught_message(ctx), error_length);
		fz_drop_context(ctx);
		return NULL;
	}
	return ctx;
}

SAL_API sal_doc *salpdf_open(const char *path_utf8, const char *password, int *status, char *error, int error_length)
{
	fz_context *ctx = sal_new_context(error, error_length);
	sal_doc *d = NULL;
	int result = SAL_OK;
	if (!ctx)
	{
		*status = SAL_ERROR;
		return NULL;
	}
	fz_var(d);
	fz_try(ctx)
	{
		d = sal_new(ctx);
		d->doc = fz_open_document(ctx, path_utf8);
		d->pdf = pdf_specifics(ctx, d->doc);
		if (fz_needs_password(ctx, d->doc))
		{
			if (!password || !fz_authenticate_password(ctx, d->doc, password))
				result = SAL_PASSWORD;
		}
		else if (password && *password && !fz_authenticate_password(ctx, d->doc, password))
		{
			/* A file anyone may open, given a password: its permissions (owner) password lifts its restrictions. A wrong
			   one leaves the keys invalid, so the empty user password is authenticated again. */
			fz_authenticate_password(ctx, d->doc, "");
		}
	}
	fz_catch(ctx)
	{
		result = SAL_ERROR;
		if (error && error_length > 0) fz_strlcpy(error, fz_caught_message(ctx), error_length);
	}
	*status = result;
	if (result != SAL_OK)
	{
		if (d) sal_free(d);
		else fz_drop_context(ctx);
		return NULL;
	}
	return d;
}

SAL_API sal_doc *salpdf_create(int *status, char *error, int error_length)
{
	fz_context *ctx = sal_new_context(error, error_length);
	sal_doc *d = NULL;
	if (!ctx)
	{
		*status = SAL_ERROR;
		return NULL;
	}
	fz_var(d);
	fz_try(ctx)
	{
		d = sal_new(ctx);
		d->pdf = pdf_create_document(ctx);
		d->doc = (fz_document *)d->pdf;
	}
	fz_catch(ctx)
	{
		if (error && error_length > 0) fz_strlcpy(error, fz_caught_message(ctx), error_length);
		*status = SAL_ERROR;
		if (d) sal_free(d);
		else fz_drop_context(ctx);
		return NULL;
	}
	*status = SAL_OK;
	return d;
}

SAL_API void salpdf_close(sal_doc *d)
{
	if (d) sal_free(d);
}

/* ------------------------------------------------------------------------------------------------------------------ */
/* document info                                                                                                      */

SAL_API int salpdf_page_count(sal_doc *d)
{
	int count = -1;
	fz_try(d->ctx)
		count = fz_count_pages(d->ctx, d->doc);
	fz_catch(d->ctx)
		sal_set_error(d, fz_caught_message(d->ctx));
	return count;
}

/* 1 = encrypted, 0 = not, -1 = error */
SAL_API int salpdf_is_encrypted(sal_doc *d)
{
	char buf[64];
	int n = -1;
	fz_try(d->ctx)
		n = fz_lookup_metadata(d->ctx, d->doc, FZ_META_ENCRYPTION, buf, sizeof buf);
	fz_catch(d->ctx)
	{
		sal_set_error(d, fz_caught_message(d->ctx));
		return -1;
	}
	return n > 0 && strcmp(buf, "None") != 0 ? 1 : 0;
}

/* What the document allows the user who opened it (the owner password allows everything): 1 print, 2 copy and extract,
   4 edit, 8 annotate and fill forms; -1 = error. MuPDF itself ignores these; SalPDF honours them as PDF readers should. */
SAL_API int salpdf_permissions(sal_doc *d)
{
	int p = 0;
	fz_try(d->ctx)
	{
		if (fz_has_permission(d->ctx, d->doc, FZ_PERMISSION_PRINT)) p |= 1;
		if (fz_has_permission(d->ctx, d->doc, FZ_PERMISSION_COPY)) p |= 2;
		if (fz_has_permission(d->ctx, d->doc, FZ_PERMISSION_EDIT)) p |= 4;
		if (fz_has_permission(d->ctx, d->doc, FZ_PERMISSION_ANNOTATE)) p |= 8;
	}
	fz_catch(d->ctx)
	{
		sal_set_error(d, fz_caught_message(d->ctx));
		return -1;
	}
	return p;
}

SAL_API int salpdf_page_bounds(sal_doc *d, int page_number, float *x0, float *y0, float *x1, float *y1)
{
	fz_context *ctx = d->ctx;
	fz_page *page = NULL;
	int result = SAL_OK;
	fz_var(page);
	fz_try(ctx)
	{
		fz_rect r;
		page = fz_load_page(ctx, d->doc, page_number);
		r = fz_bound_page(ctx, page);
		*x0 = r.x0; *y0 = r.y0; *x1 = r.x1; *y1 = r.y1;
	}
	fz_always(ctx)
		fz_drop_page(ctx, page);
	fz_catch(ctx)
		result = sal_fail(d);
	return result;
}

/* ------------------------------------------------------------------------------------------------------------------ */
/* reflowable documents (EPUB, FB2, XHTML) and outlines                                                               */

/* 1 when the document flows its text into pages (EPUB and the like), 0 for fixed pages (PDF, images), -1 on error. */
SAL_API int salpdf_is_reflowable(sal_doc *d)
{
	int reflowable = -1;
	fz_try(d->ctx)
		reflowable = fz_is_document_reflowable(d->ctx, d->doc) ? 1 : 0;
	fz_catch(d->ctx)
		sal_set_error(d, fz_caught_message(d->ctx));
	return reflowable;
}

/* Lays a reflowable document out on pages of w x h points with body text of `em` points, styled with `user_css`
   (NULL or "" for none) on top of the book's own style. Page numbers change: keep the place with a bookmark. */
SAL_API int salpdf_layout(sal_doc *d, float w, float h, float em, const char *user_css)
{
	int result = SAL_OK;
	fz_try(d->ctx)
	{
		fz_style_document(d->ctx, d->doc, 1, user_css && *user_css ? user_css : NULL);
		fz_layout_document(d->ctx, d->doc, w, h, em);
	}
	fz_catch(d->ctx)
		result = sal_fail(d);
	return result;
}

/* Where page `page_number` is: its chapter (EPUB spine item; 0 for fixed-page documents) and its page within that
   chapter. A place in a book is kept by the managed side as chapter + text offset, which survives another layout. */
SAL_API int salpdf_page_location(sal_doc *d, int page_number, int *chapter, int *page)
{
	int result = SAL_OK;
	fz_try(d->ctx)
	{
		fz_location location = fz_location_from_page_number(d->ctx, d->doc, page_number);
		*chapter = location.chapter;
		*page = location.page;
	}
	fz_catch(d->ctx)
		result = sal_fail(d);
	return result;
}

/* Number of pages of `chapter` in the current layout; -1 when there is no such chapter or on error. */
SAL_API int salpdf_chapter_pages(sal_doc *d, int chapter)
{
	int count = -1;
	fz_try(d->ctx)
	{
		if (chapter >= 0 && chapter < fz_count_chapters(d->ctx, d->doc))
			count = fz_count_chapter_pages(d->ctx, d->doc, chapter);
	}
	fz_catch(d->ctx)
	{
		sal_set_error(d, fz_caught_message(d->ctx));
		count = -1;
	}
	return count;
}

/* The page number of page `page` of `chapter`; -1 on error. */
SAL_API int salpdf_page_number(sal_doc *d, int chapter, int page)
{
	int page_number = -1;
	fz_try(d->ctx)
		page_number = fz_page_number_from_location(d->ctx, d->doc, fz_make_location(chapter, page));
	fz_catch(d->ctx)
	{
		sal_set_error(d, fz_caught_message(d->ctx));
		page_number = -1;
	}
	return page_number;
}

static void put_outline(fz_context *ctx, fz_document *doc, fz_buffer *buf, fz_outline *item, int level)
{
	for (; item; item = item->next)
	{
		const char *title = item->title ? item->title : "";
		int length = (int)strlen(title);
		int page = -1;
		float y = 0;
		fz_location location = item->page;
		if (location.chapter < 0 && item->uri && !fz_is_external_link(ctx, item->uri))
			location = fz_resolve_link(ctx, doc, item->uri, NULL, &y);
		else
			y = item->y;
		if (location.chapter >= 0 && location.page >= 0)
			page = fz_page_number_from_location(ctx, doc, location);
		fz_append_int32_le(ctx, buf, level);
		fz_append_int32_le(ctx, buf, page);
		fz_append_data(ctx, buf, &y, sizeof y);
		fz_append_int32_le(ctx, buf, length);
		fz_append_data(ctx, buf, title, (size_t)length);
		while (length++ % 4) fz_append_byte(ctx, buf, 0);
		if (item->down)
			put_outline(ctx, doc, buf, item->down, level + 1);
	}
}

/* The table of contents in reading order, one record per entry: level (0 = top), page (-1 = none), y (float, points
   from the top of that page), title length, UTF-8 title padded to 4 bytes. Little-endian. Free with salpdf_buffer_drop. */
SAL_API fz_buffer *salpdf_outline(sal_doc *d, unsigned char **data, size_t *length)
{
	fz_context *ctx = d->ctx;
	fz_outline *outline = NULL;
	fz_buffer *buf = NULL;
	fz_var(outline);
	fz_var(buf);
	fz_try(ctx)
	{
		outline = fz_load_outline(ctx, d->doc);
		buf = fz_new_buffer(ctx, 4096);
		put_outline(ctx, d->doc, buf, outline, 0);
		*length = fz_buffer_storage(ctx, buf, data);
	}
	fz_always(ctx)
		fz_drop_outline(ctx, outline);
	fz_catch(ctx)
	{
		fz_drop_buffer(ctx, buf);
		sal_set_error(d, fz_caught_message(ctx));
		return NULL;
	}
	return buf;
}

/* The links of a page, one record per link: x0, y0, x1, y1 (floats, points, origin top-left), the page it leads to
   (-1 = a web address or nowhere), y on that page (float), URI length, UTF-8 URI padded to 4 bytes. Little-endian.
   Free with salpdf_buffer_drop. */
SAL_API fz_buffer *salpdf_links(sal_doc *d, int page_number, unsigned char **data, size_t *length)
{
	fz_context *ctx = d->ctx;
	fz_page *page = NULL;
	fz_link *links = NULL, *link;
	fz_buffer *buf = NULL;
	fz_var(page);
	fz_var(links);
	fz_var(buf);
	fz_try(ctx)
	{
		page = fz_load_page(ctx, d->doc, page_number);
		links = fz_load_links(ctx, page);
		buf = fz_new_buffer(ctx, 1024);
		for (link = links; link; link = link->next)
		{
			const char *uri = link->uri ? link->uri : "";
			int size = (int)strlen(uri), target = -1;
			float y = 0;
			if (*uri && !fz_is_external_link(ctx, uri))
			{
				fz_location location = fz_resolve_link(ctx, d->doc, uri, NULL, &y);
				if (location.chapter >= 0 && location.page >= 0) target = fz_page_number_from_location(ctx, d->doc, location);
			}
			fz_append_data(ctx, buf, &link->rect.x0, sizeof(float));
			fz_append_data(ctx, buf, &link->rect.y0, sizeof(float));
			fz_append_data(ctx, buf, &link->rect.x1, sizeof(float));
			fz_append_data(ctx, buf, &link->rect.y1, sizeof(float));
			fz_append_int32_le(ctx, buf, target);
			fz_append_data(ctx, buf, &y, sizeof y);
			fz_append_int32_le(ctx, buf, size);
			fz_append_data(ctx, buf, uri, (size_t)size);
			while (size++ % 4) fz_append_byte(ctx, buf, 0);
		}
		*length = fz_buffer_storage(ctx, buf, data);
	}
	fz_always(ctx)
	{
		fz_drop_link(ctx, links);
		fz_drop_page(ctx, page);
	}
	fz_catch(ctx)
	{
		fz_drop_buffer(ctx, buf);
		sal_set_error(d, fz_caught_message(ctx));
		return NULL;
	}
	return buf;
}

/* Metadata by MuPDF key ("info:Title", "format", ...). Returns bytes needed incl. terminator, -1 if absent, -2 on error. */
SAL_API int salpdf_get_metadata(sal_doc *d, const char *key, char *buf, int size)
{
	int n = -2;
	fz_try(d->ctx)
		n = fz_lookup_metadata(d->ctx, d->doc, key, buf, size > 0 ? (size_t)size : 0);
	fz_catch(d->ctx)
		sal_set_error(d, fz_caught_message(d->ctx));
	return n;
}

SAL_API int salpdf_set_metadata(sal_doc *d, const char *key, const char *value)
{
	int result = SAL_OK;
	fz_try(d->ctx)
		fz_set_metadata(d->ctx, d->doc, key, value);
	fz_catch(d->ctx)
		result = sal_fail(d);
	return result;
}

/* Text value of a key in the page dictionary (e.g. legacy /SalPDFTextEdits). Same return convention as get_metadata. */
SAL_API int salpdf_get_page_string(sal_doc *d, int page_number, const char *key, char *buf, int size)
{
	int n = -2;
	if (!sal_require_pdf(d)) return -2;
	fz_try(d->ctx)
	{
		pdf_obj *value = pdf_dict_gets(d->ctx, pdf_lookup_page_obj(d->ctx, d->pdf, page_number), key);
		if (!value)
			n = -1;
		else
		{
			const char *text = pdf_to_text_string(d->ctx, value);
			n = (int)strlen(text) + 1;
			if (buf && size > 0) fz_strlcpy(buf, text, (size_t)size);
		}
	}
	fz_catch(d->ctx)
		sal_set_error(d, fz_caught_message(d->ctx));
	return n;
}

/* ------------------------------------------------------------------------------------------------------------------ */
/* rendering                                                                                                          */

/* Renders a page (with its annotations unless contents_only) to a BGR pixmap on white, like fz_new_pixmap_from_page (no alpha).
   Returns the pixmap; free with salpdf_pixmap_drop. */
SAL_API fz_pixmap *salpdf_render(sal_doc *d, int page_number, float dpi, int contents_only,
	int *width, int *height, int *stride, int *components, unsigned char **samples)
{
	fz_context *ctx = d->ctx;
	fz_page *page = NULL;
	fz_device *dev = NULL;
	fz_pixmap *pix = NULL;
	fz_var(page);
	fz_var(dev);
	fz_var(pix);
	memset(&d->cookie, 0, sizeof d->cookie);
	fz_try(ctx)
	{
		fz_matrix ctm = fz_scale(dpi / 72.0f, dpi / 72.0f);
		fz_irect bbox;
		page = fz_load_page(ctx, d->doc, page_number);
		bbox = fz_round_rect(fz_transform_rect(fz_bound_page(ctx, page), ctm));
		pix = fz_new_pixmap_with_bbox(ctx, fz_device_bgr(ctx), bbox, NULL, 0);
		fz_clear_pixmap_with_value(ctx, pix, 255);
		dev = fz_new_draw_device(ctx, ctm, pix);
		if (contents_only)
			fz_run_page_contents(ctx, page, dev, fz_identity, &d->cookie);
		else
			fz_run_page(ctx, page, dev, fz_identity, &d->cookie);
		fz_close_device(ctx, dev);
		if (d->cookie.abort)
			fz_throw(ctx, FZ_ERROR_GENERIC, "cancelled");
		*width = fz_pixmap_width(ctx, pix);
		*height = fz_pixmap_height(ctx, pix);
		*stride = (int)fz_pixmap_stride(ctx, pix);
		*components = fz_pixmap_components(ctx, pix);
		*samples = fz_pixmap_samples(ctx, pix);
	}
	fz_always(ctx)
	{
		fz_drop_device(ctx, dev);
		fz_drop_page(ctx, page);
	}
	fz_catch(ctx)
	{
		fz_drop_pixmap(ctx, pix);
		sal_set_error(d, fz_caught_message(ctx));
		return NULL;
	}
	return pix;
}

SAL_API void salpdf_pixmap_drop(sal_doc *d, fz_pixmap *pix)
{
	fz_drop_pixmap(d->ctx, pix);
}

/* ------------------------------------------------------------------------------------------------------------------ */
/* structured text, images, vectors                                                                                   */

static void put_rect(fz_context *ctx, fz_buffer *buf, int tag, fz_rect r, float k)
{
	float v[4] = { r.x0 * k, r.y0 * k, r.x1 * k, r.y1 * k };
	fz_append_int32_le(ctx, buf, tag);
	fz_append_data(ctx, buf, v, sizeof v);
}

static int font_index(fz_context *ctx, fz_buffer *buf, fz_font **fonts, int *count, fz_font *font)
{
	int i, style = 0;
	const char *name;
	size_t n;
	if (!font) return -1;
	for (i = 0; i < *count; i++)
		if (fonts[i] == font) return i;
	if (*count >= SAL_MAX_FONTS) return -1;
	name = fz_font_name(ctx, font);
	n = name ? strlen(name) : 0;
	if (fz_font_is_bold(ctx, font)) style |= SAL_STYLE_BOLD;
	if (fz_font_is_italic(ctx, font)) style |= SAL_STYLE_ITALIC;
	if (fz_font_is_monospaced(ctx, font)) style |= SAL_STYLE_MONO;
	if (fz_font_is_serif(ctx, font)) style |= SAL_STYLE_SERIF;
	fonts[*count] = font;
	fz_append_int32_le(ctx, buf, 4);
	fz_append_int32_le(ctx, buf, *count);
	fz_append_int32_le(ctx, buf, style);
	fz_append_int32_le(ctx, buf, (int)n);
	if (n) fz_append_data(ctx, buf, name, n);
	while (n++ % 4) fz_append_byte(ctx, buf, 0);
	return (*count)++;
}

/* k scales coordinates back to points (1 unless the page was run with a scaling matrix, as for OCR). */
static void put_blocks(fz_context *ctx, fz_buffer *buf, fz_stext_block *block, fz_font **fonts, int *font_count, float k)
{
	for (; block; block = block->next)
	{
		if (block->type == FZ_STEXT_BLOCK_TEXT)
		{
			fz_stext_line *line;
			put_rect(ctx, buf, 1, block->bbox, k);
			for (line = block->u.t.first_line; line; line = line->next)
			{
				fz_stext_char *ch;
				put_rect(ctx, buf, 2, line->bbox, k);
				for (ch = line->first_char; ch; ch = ch->next)
				{
					int font = font_index(ctx, buf, fonts, font_count, ch->font);
					fz_rect r = fz_rect_from_quad(ch->quad);
					float v[5] = { r.x0 * k, r.y0 * k, r.x1 * k, r.y1 * k, ch->size * k };
					fz_append_int32_le(ctx, buf, 3);
					fz_append_int32_le(ctx, buf, ch->c);
					fz_append_data(ctx, buf, v, sizeof v);
					fz_append_int32_le(ctx, buf, (int)ch->argb);
					fz_append_int32_le(ctx, buf, font);
					fz_append_int32_le(ctx, buf, ch->flags);
					{
						float baseline = ch->origin.y * k;
						fz_append_data(ctx, buf, &baseline, sizeof baseline);
						if (fabsf(ch->origin.x - r.x0) > ch->size * 0.01f)
						{
							float x = ch->origin.x * k;
							fz_append_int32_le(ctx, buf, 7);
							fz_append_data(ctx, buf, &x, sizeof x);
						}
					}
				}
			}
		}
		else if (block->type == FZ_STEXT_BLOCK_IMAGE)
		{
			put_rect(ctx, buf, 5, block->bbox, k);
			fz_append_int32_le(ctx, buf, block->u.i.image ? block->u.i.image->w : 0);
			fz_append_int32_le(ctx, buf, block->u.i.image ? block->u.i.image->h : 0);
		}
		else if (block->type == FZ_STEXT_BLOCK_VECTOR)
		{
			put_rect(ctx, buf, 6, block->bbox, k);
			fz_append_int32_le(ctx, buf, (int)block->u.v.flags);
			fz_append_int32_le(ctx, buf, (int)block->u.v.argb);
		}
		else if (block->type == FZ_STEXT_BLOCK_STRUCT && block->u.s.down)
		{
			put_blocks(ctx, buf, block->u.s.down->first_block, fonts, font_count, k);
		}
	}
}

/* Page record stream (see header). flags = fz_stext_options.flags. Free with salpdf_buffer_drop. */
SAL_API fz_buffer *salpdf_stext(sal_doc *d, int page_number, int flags, unsigned char **data, size_t *length,
	float *page_width, float *page_height)
{
	fz_context *ctx = d->ctx;
	fz_page *page = NULL;
	fz_stext_page *text = NULL;
	fz_buffer *buf = NULL;
	fz_font *fonts[SAL_MAX_FONTS];
	int font_count = 0;
	fz_var(page);
	fz_var(text);
	fz_var(buf);
	fz_try(ctx)
	{
		fz_stext_options options = { 0 };
		fz_rect bounds;
		options.flags = flags;
		page = fz_load_page(ctx, d->doc, page_number);
		bounds = fz_bound_page(ctx, page);
		*page_width = bounds.x1 - bounds.x0;
		*page_height = bounds.y1 - bounds.y0;
		text = fz_new_stext_page_from_page(ctx, page, &options);
		buf = fz_new_buffer(ctx, 64 * 1024);
		put_blocks(ctx, buf, text->first_block, fonts, &font_count, 1);
		*length = fz_buffer_storage(ctx, buf, data);
	}
	fz_always(ctx)
	{
		fz_drop_stext_page(ctx, text);
		fz_drop_page(ctx, page);
	}
	fz_catch(ctx)
	{
		fz_drop_buffer(ctx, buf);
		sal_set_error(d, fz_caught_message(ctx));
		return NULL;
	}
	return buf;
}

SAL_API void salpdf_buffer_drop(sal_doc *d, fz_buffer *buf)
{
	fz_drop_buffer(d->ctx, buf);
}

static int ocr_progress(fz_context *ctx, void *arg, int percent)
{
	(void)ctx;
	(void)percent;
	return ((sal_doc *)arg)->abort ? 1 : 0;
}

/* Recognises the text of a page rendered at `dpi` with Tesseract (languages such as "ind+eng", traineddata files in
   `datadir`) and returns it as a page record stream in points, like salpdf_stext. Fails when this build has no OCR.
   salpdf_abort stops it. Free with salpdf_buffer_drop. */
SAL_API fz_buffer *salpdf_ocr(sal_doc *d, int page_number, float dpi, const char *language, const char *datadir,
	unsigned char **data, size_t *length, float *page_width, float *page_height)
{
	fz_context *ctx = d->ctx;
	fz_page *page = NULL;
	fz_stext_page *text = NULL;
	fz_device *target = NULL, *ocr = NULL;
	fz_buffer *buf = NULL;
	fz_font *fonts[SAL_MAX_FONTS];
	int font_count = 0;
	fz_var(page);
	fz_var(text);
	fz_var(target);
	fz_var(ocr);
	fz_var(buf);
	d->abort = 0;
	fz_try(ctx)
	{
		fz_stext_options options = { 0 };
		fz_matrix ctm = fz_scale(dpi / 72.0f, dpi / 72.0f);
		fz_rect bounds;
		page = fz_load_page(ctx, d->doc, page_number);
		bounds = fz_bound_page(ctx, page);
		*page_width = bounds.x1 - bounds.x0;
		*page_height = bounds.y1 - bounds.y0;
		text = fz_new_stext_page(ctx, fz_transform_rect(bounds, ctm));
		target = fz_new_stext_device(ctx, text, &options);
		ocr = fz_new_ocr_device(ctx, target, ctm, bounds, 1, language, datadir, ocr_progress, d);
		fz_run_page(ctx, page, ocr, ctm, NULL);
		fz_close_device(ctx, ocr);
		fz_close_device(ctx, target);
		buf = fz_new_buffer(ctx, 16 * 1024);
		put_blocks(ctx, buf, text->first_block, fonts, &font_count, 72.0f / dpi);
		*length = fz_buffer_storage(ctx, buf, data);
	}
	fz_always(ctx)
	{
		fz_drop_device(ctx, ocr);
		fz_drop_device(ctx, target);
		fz_drop_stext_page(ctx, text);
		fz_drop_page(ctx, page);
	}
	fz_catch(ctx)
	{
		fz_drop_buffer(ctx, buf);
		sal_set_error(d, d->abort ? "cancelled" : fz_caught_message(ctx));
		return NULL;
	}
	return buf;
}

/* Asks a running salpdf_ocr or salpdf_render on this document to stop. Safe to call from another thread. */
SAL_API void salpdf_abort(sal_doc *d)
{
	if (d)
	{
		d->abort = 1;
		d->cookie.abort = 1;
	}
}

/* Constants of this MuPDF build, so the managed side never hard-codes them. */
SAL_API int salpdf_constant(int which)
{
	switch (which)
	{
	case 0: return FZ_STEXT_BOLD;
	case 1: return FZ_STEXT_PRESERVE_IMAGES;
	case 2: return FZ_STEXT_COLLECT_VECTORS;
	case 3: return FZ_STEXT_VECTOR_IS_STROKED;
	case 4: return FZ_STEXT_VECTOR_IS_RECTANGLE;
	default: return 0;
	}
}

/* ------------------------------------------------------------------------------------------------------------------ */
/* page editing                                                                                                       */

SAL_API int salpdf_get_rotation(sal_doc *d, int page_number, int *degrees)
{
	int result = SAL_OK;
	if (!sal_require_pdf(d)) return SAL_NOT_PDF;
	fz_try(d->ctx)
	{
		pdf_obj *page = pdf_lookup_page_obj(d->ctx, d->pdf, page_number);
		int value = pdf_to_int(d->ctx, pdf_dict_get_inheritable(d->ctx, page, PDF_NAME(Rotate)));
		*degrees = ((value % 360) + 360) % 360;
	}
	fz_catch(d->ctx)
		result = sal_fail(d);
	return result;
}

SAL_API int salpdf_set_rotation(sal_doc *d, int page_number, int degrees)
{
	int result = SAL_OK;
	if (!sal_require_pdf(d)) return SAL_NOT_PDF;
	fz_try(d->ctx)
	{
		pdf_obj *page = pdf_lookup_page_obj(d->ctx, d->pdf, page_number);
		pdf_dict_put_int(d->ctx, page, PDF_NAME(Rotate), ((degrees / 90 % 4) + 4) % 4 * 90);
	}
	fz_catch(d->ctx)
		result = sal_fail(d);
	return result;
}

SAL_API int salpdf_delete_page(sal_doc *d, int page_number)
{
	int result = SAL_OK;
	if (!sal_require_pdf(d)) return SAL_NOT_PDF;
	fz_try(d->ctx)
		pdf_delete_page(d->ctx, d->pdf, page_number);
	fz_catch(d->ctx)
		result = sal_fail(d);
	return result;
}

SAL_API int salpdf_move_page(sal_doc *d, int from, int to)
{
	fz_context *ctx = d->ctx;
	pdf_obj *page = NULL;
	int result = SAL_OK;
	if (!sal_require_pdf(d)) return SAL_NOT_PDF;
	fz_var(page);
	fz_try(ctx)
	{
		page = pdf_keep_obj(ctx, pdf_lookup_page_obj(ctx, d->pdf, from));
		pdf_delete_page(ctx, d->pdf, from);
		pdf_insert_page(ctx, d->pdf, to, page);
	}
	fz_always(ctx)
		pdf_drop_obj(ctx, page);
	fz_catch(ctx)
		result = sal_fail(d);
	return result;
}

/* A new PDF with the pages of a non-PDF document (an image, a multi-page TIFF, ...), drawn through the PDF device so
   images keep their compressed data where MuPDF can pass it through. */
/* The pages of src as a new PDF (text stays text). `progress` (may be NULL) is called after every page with `total`
   as the whole; when it asks to stop, *result becomes SAL_CANCELLED and the pages so far are returned. */
static pdf_document *convert_pages_to_pdf(fz_context *ctx, fz_document *src, sal_progress_fn progress, void *user,
	int total, int *result)
{
	pdf_document *pdf = pdf_create_document(ctx);
	fz_page *page = NULL;
	fz_device *dev = NULL;
	pdf_obj *resources = NULL, *page_obj = NULL;
	fz_buffer *contents = NULL;
	fz_var(page);
	fz_var(dev);
	fz_var(resources);
	fz_var(page_obj);
	fz_var(contents);
	fz_try(ctx)
	{
		int i, n = fz_count_pages(ctx, src);
		for (i = 0; i < n; i++)
		{
			fz_rect box;
			page = fz_load_page(ctx, src, i);
			box = fz_bound_page(ctx, page);
			dev = pdf_page_write(ctx, pdf, box, &resources, &contents);
			fz_run_page(ctx, page, dev, fz_identity, NULL);
			fz_close_device(ctx, dev);
			fz_drop_device(ctx, dev);
			dev = NULL;
			page_obj = pdf_add_page(ctx, pdf, box, 0, resources, contents);
			pdf_insert_page(ctx, pdf, -1, page_obj);
			pdf_drop_obj(ctx, page_obj);
			page_obj = NULL;
			pdf_drop_obj(ctx, resources);
			resources = NULL;
			fz_drop_buffer(ctx, contents);
			contents = NULL;
			fz_drop_page(ctx, page);
			page = NULL;
			if (progress && progress(user, i + 1, total))
			{
				*result = SAL_CANCELLED;
				break;
			}
		}
	}
	fz_always(ctx)
	{
		fz_drop_device(ctx, dev);
		pdf_drop_obj(ctx, page_obj);
		pdf_drop_obj(ctx, resources);
		fz_drop_buffer(ctx, contents);
		fz_drop_page(ctx, page);
	}
	fz_catch(ctx)
	{
		pdf_drop_document(ctx, pdf);
		fz_rethrow(ctx);
	}
	return pdf;
}

static pdf_document *convert_to_pdf(fz_context *ctx, fz_document *src)
{
	int result = SAL_OK;
	return convert_pages_to_pdf(ctx, src, NULL, NULL, 0, &result);
}

/* Decrypted PDF snapshot of the whole document, used to import its pages into another document. A non-PDF document
   (an image) is converted to PDF first. */
SAL_API fz_buffer *salpdf_snapshot(sal_doc *d, unsigned char **data, size_t *length)
{
	fz_context *ctx = d->ctx;
	fz_buffer *buf = NULL;
	fz_output *out = NULL;
	pdf_document *converted = NULL;
	fz_var(buf);
	fz_var(out);
	fz_var(converted);
	fz_try(ctx)
	{
		pdf_write_options options = pdf_default_write_options;
		pdf_document *pdf = d->pdf ? d->pdf : (converted = convert_to_pdf(ctx, d->doc));
		options.do_encrypt = PDF_ENCRYPT_NONE;
		buf = fz_new_buffer(ctx, 64 * 1024);
		out = fz_new_output_with_buffer(ctx, buf);
		pdf_write_document(ctx, pdf, out, &options);
		fz_close_output(ctx, out);
		*length = fz_buffer_storage(ctx, buf, data);
	}
	fz_always(ctx)
	{
		fz_drop_output(ctx, out);
		pdf_drop_document(ctx, converted);
	}
	fz_catch(ctx)
	{
		fz_drop_buffer(ctx, buf);
		sal_set_error(d, fz_caught_message(ctx));
		return NULL;
	}
	return buf;
}

/* --- e-book (or any document MuPDF lays out) to PDF, with its contents, links and title ---------------------------- */

#define SAL_PDF_OUTLINE 1  /* the table of contents becomes bookmarks */
#define SAL_PDF_LINKS 2    /* links stay links: to the web, and to places in the book */
#define SAL_PDF_METADATA 4 /* title and author (all an e-book tells), and more when the source has them */

/* A destination on page `number` of pdf, `y` points from the top of the page (< 0: the top of the page as it is shown). */
static pdf_obj *sal_new_dest(fz_context *ctx, pdf_document *pdf, int number, float y)
{
	pdf_obj *page, *dest;
	fz_rect box;
	if (number < 0 || number >= pdf_count_pages(ctx, pdf)) return NULL;
	page = pdf_lookup_page_obj(ctx, pdf, number);
	box = pdf_dict_get_rect(ctx, page, PDF_NAME(MediaBox));
	dest = pdf_new_array(ctx, pdf, 5);
	pdf_array_push(ctx, dest, page);
	pdf_array_push(ctx, dest, PDF_NAME(XYZ));
	pdf_array_push(ctx, dest, PDF_NULL);
	if (y >= 0) pdf_array_push_real(ctx, dest, box.y1 - y);
	else pdf_array_push(ctx, dest, PDF_NULL);
	pdf_array_push(ctx, dest, PDF_NULL);
	return dest;
}

/* The destination of a link or contents entry of src in pdf, whose pages are src's pages in order; NULL if none. */
static pdf_obj *sal_dest_of(fz_context *ctx, pdf_document *pdf, fz_document *src, fz_location loc, float y)
{
	if (loc.chapter < 0 || loc.page < 0) return NULL;
	return sal_new_dest(ctx, pdf, fz_page_number_from_location(ctx, src, loc), y);
}

static pdf_obj *sal_uri_action(fz_context *ctx, pdf_document *pdf, const char *uri)
{
	pdf_obj *action = pdf_new_dict(ctx, pdf, 2);
	pdf_dict_put(ctx, action, PDF_NAME(S), PDF_NAME(URI));
	pdf_dict_put_string(ctx, action, PDF_NAME(URI), uri, strlen(uri));
	return action;
}

/* Writes the entries of `node` and its siblings below `parent`; returns how many entries show when the PDF opens. */
static int sal_put_outline(fz_context *ctx, pdf_document *pdf, fz_document *src, fz_outline *node, pdf_obj *parent)
{
	pdf_obj *prev = NULL, *item = NULL, *target = NULL;
	fz_location location;
	float y;
	int shown = 0;
	fz_var(item);
	fz_var(target);
	fz_var(prev);
	fz_try(ctx)
	{
		for (; node; node = node->next)
		{
			item = pdf_add_new_dict(ctx, pdf, 8);
			pdf_dict_put_text_string(ctx, item, PDF_NAME(Title), node->title ? node->title : "");
			pdf_dict_put(ctx, item, PDF_NAME(Parent), parent);
			location = node->page;
			y = node->y;
			if (location.chapter < 0 && node->uri && !fz_is_external_link(ctx, node->uri))
				location = fz_resolve_link(ctx, src, node->uri, NULL, &y);
			target = sal_dest_of(ctx, pdf, src, location, y);
			if (target) pdf_dict_put(ctx, item, PDF_NAME(Dest), target);
			else if (node->uri && fz_is_external_link(ctx, node->uri))
				pdf_dict_put_drop(ctx, item, PDF_NAME(A), sal_uri_action(ctx, pdf, node->uri));
			pdf_drop_obj(ctx, target);
			target = NULL;
			if (prev)
			{
				pdf_dict_put(ctx, prev, PDF_NAME(Next), item);
				pdf_dict_put(ctx, item, PDF_NAME(Prev), prev);
			}
			else pdf_dict_put(ctx, parent, PDF_NAME(First), item);
			pdf_dict_put(ctx, parent, PDF_NAME(Last), item);
			shown++;
			if (node->down)
			{
				/* Only the top level opens: a long book's contents would otherwise fill the panel. */
				int below = sal_put_outline(ctx, pdf, src, node->down, item);
				int open = parent == pdf_dict_get(ctx, pdf_dict_get(ctx, pdf_trailer(ctx, pdf), PDF_NAME(Root)), PDF_NAME(Outlines)) && node->is_open;
				pdf_dict_put_int(ctx, item, PDF_NAME(Count), open ? below : -below);
				if (open) shown += below;
			}
			pdf_drop_obj(ctx, prev);
			prev = item;
			item = NULL;
		}
	}
	fz_always(ctx)
	{
		pdf_drop_obj(ctx, prev);
		pdf_drop_obj(ctx, item);
		pdf_drop_obj(ctx, target);
	}
	fz_catch(ctx)
		fz_rethrow(ctx);
	return shown;
}

static void sal_copy_outline(fz_context *ctx, pdf_document *pdf, fz_document *src)
{
	fz_outline *outline = NULL;
	pdf_obj *outlines = NULL;
	fz_var(outline);
	fz_var(outlines);
	fz_try(ctx)
	{
		outline = fz_load_outline(ctx, src);
		if (outline)
		{
			pdf_obj *root = pdf_dict_get(ctx, pdf_trailer(ctx, pdf), PDF_NAME(Root));
			outlines = pdf_add_new_dict(ctx, pdf, 4);
			pdf_dict_put(ctx, outlines, PDF_NAME(Type), PDF_NAME(Outlines));
			pdf_dict_put(ctx, root, PDF_NAME(Outlines), outlines);
			pdf_dict_put_int(ctx, outlines, PDF_NAME(Count), sal_put_outline(ctx, pdf, src, outline, outlines));
			pdf_dict_put(ctx, root, PDF_NAME(PageMode), PDF_NAME(UseOutlines));
		}
	}
	fz_always(ctx)
	{
		fz_drop_outline(ctx, outline);
		pdf_drop_obj(ctx, outlines);
	}
	fz_catch(ctx)
		fz_rethrow(ctx);
}

/* The links of src page `number` on the same page of pdf. */
static void sal_copy_links(fz_context *ctx, pdf_document *pdf, fz_document *src, int number)
{
	fz_page *page = NULL;
	fz_link *links = NULL, *link;
	pdf_obj *annot = NULL, *target = NULL;
	fz_var(page);
	fz_var(links);
	fz_var(annot);
	fz_var(target);
	fz_try(ctx)
	{
		pdf_obj *page_obj = pdf_lookup_page_obj(ctx, pdf, number);
		float height = pdf_dict_get_rect(ctx, page_obj, PDF_NAME(MediaBox)).y1;
		page = fz_load_page(ctx, src, number);
		links = fz_load_links(ctx, page);
		for (link = links; link; link = link->next)
		{
			pdf_obj *annots, *border, *rect;
			if (!link->uri || fz_is_empty_rect(link->rect)) continue;
			if (fz_is_external_link(ctx, link->uri)) target = sal_uri_action(ctx, pdf, link->uri);
			else
			{
				fz_link_dest dest = fz_resolve_link_dest(ctx, src, link->uri);
				target = sal_dest_of(ctx, pdf, src, dest.loc, dest.type == FZ_LINK_DEST_XYZ ? dest.y : -1);
			}
			if (!target) continue;
			annot = pdf_add_new_dict(ctx, pdf, 6);
			pdf_dict_put(ctx, annot, PDF_NAME(Type), PDF_NAME(Annot));
			pdf_dict_put(ctx, annot, PDF_NAME(Subtype), PDF_NAME(Link));
			rect = pdf_dict_put_array(ctx, annot, PDF_NAME(Rect), 4);
			pdf_array_push_real(ctx, rect, link->rect.x0);
			pdf_array_push_real(ctx, rect, height - link->rect.y1);
			pdf_array_push_real(ctx, rect, link->rect.x1);
			pdf_array_push_real(ctx, rect, height - link->rect.y0);
			border = pdf_dict_put_array(ctx, annot, PDF_NAME(Border), 3);
			pdf_array_push_int(ctx, border, 0);
			pdf_array_push_int(ctx, border, 0);
			pdf_array_push_int(ctx, border, 0);
			pdf_dict_put(ctx, annot, pdf_is_array(ctx, target) ? PDF_NAME(Dest) : PDF_NAME(A), target);
			pdf_dict_put(ctx, annot, PDF_NAME(P), page_obj);
			annots = pdf_dict_get(ctx, page_obj, PDF_NAME(Annots));
			if (!pdf_is_array(ctx, annots)) annots = pdf_dict_put_array(ctx, page_obj, PDF_NAME(Annots), 4);
			pdf_array_push(ctx, annots, annot);
			pdf_drop_obj(ctx, annot);
			annot = NULL;
			pdf_drop_obj(ctx, target);
			target = NULL;
		}
	}
	fz_always(ctx)
	{
		pdf_drop_obj(ctx, annot);
		pdf_drop_obj(ctx, target);
		fz_drop_link(ctx, links);
		fz_drop_page(ctx, page);
	}
	fz_catch(ctx)
		fz_rethrow(ctx);
}

static void sal_copy_metadata(fz_context *ctx, pdf_document *pdf, fz_document *src)
{
	static const char *const keys[] = { FZ_META_INFO_TITLE, FZ_META_INFO_AUTHOR, FZ_META_INFO_SUBJECT, FZ_META_INFO_KEYWORDS };
	char value[1024];
	size_t i;
	for (i = 0; i < nelem(keys); i++)
		if (fz_lookup_metadata(ctx, src, keys[i], value, sizeof value) > 1)
			fz_set_metadata(ctx, &pdf->super, keys[i], value);
	fz_set_metadata(ctx, &pdf->super, FZ_META_INFO_PRODUCER, "SalPDF");
}

/* Writes a document that is not a PDF (an e-book, laid out by salpdf_layout) to path_utf8 as a PDF, page by page, with
   what `flags` (SAL_PDF_*) asks. Text stays text. `progress` (may be NULL) is called after every page and can stop the
   conversion: then nothing is written and the result is SAL_CANCELLED. */
SAL_API int salpdf_save_as_pdf(sal_doc *d, const char *path_utf8, int flags, sal_progress_fn progress, void *user)
{
	fz_context *ctx = d->ctx;
	pdf_document *pdf = NULL;
	int result = SAL_OK;
	if (d->pdf) return SAL_ERROR; /* already a PDF: saved with salpdf_save */
	fz_var(pdf);
	fz_try(ctx)
	{
		int i, n = fz_count_pages(ctx, d->doc), total = (flags & SAL_PDF_LINKS) ? 2 * n : n;
		pdf = convert_pages_to_pdf(ctx, d->doc, progress, user, total, &result);
		if (result == SAL_OK && (flags & SAL_PDF_LINKS))
			for (i = 0; i < n && result == SAL_OK; i++)
			{
				sal_copy_links(ctx, pdf, d->doc, i);
				if (progress && progress(user, n + i + 1, total)) result = SAL_CANCELLED;
			}
		if (result == SAL_OK && (flags & SAL_PDF_OUTLINE)) sal_copy_outline(ctx, pdf, d->doc);
		if (result == SAL_OK && (flags & SAL_PDF_METADATA)) sal_copy_metadata(ctx, pdf, d->doc);
		if (result == SAL_OK)
		{
			pdf_write_options options = pdf_default_write_options;
			options.do_compress = 1;
			options.do_compress_images = 1;
			options.do_compress_fonts = 1;
			options.do_use_objstms = 1;
			options.do_garbage = 1;
			pdf_save_document(ctx, pdf, path_utf8, &options);
		}
	}
	fz_always(ctx)
		pdf_drop_document(ctx, pdf);
	fz_catch(ctx)
		result = sal_fail(d);
	return result;
}

/* Removes /P (the page an annotation is on) from every annotation of a document opened only to copy pages from:
   copying an annotation would otherwise copy its page, and with it the whole page tree. */
static void strip_annot_pages(fz_context *ctx, pdf_document *doc)
{
	int i, n = pdf_count_pages(ctx, doc);
	for (i = 0; i < n; i++)
	{
		pdf_obj *annots = pdf_dict_get(ctx, pdf_lookup_page_obj(ctx, doc, i), PDF_NAME(Annots));
		int k, count = pdf_array_len(ctx, annots);
		for (k = 0; k < count; k++)
		{
			pdf_obj *annot = pdf_array_get(ctx, annots, k);
			if (pdf_is_dict(ctx, annot)) pdf_dict_del(ctx, annot, PDF_NAME(P));
		}
	}
}

/* An annotation that can go with its page into another document: not a form field (it belongs to the form of its
   document) and not a link to a place in its document (it points at a page there); web links go along. */
/* Which annotations an imported page keeps (salpdf_import_page). */
#define SAL_ANNOTS_NONE 0
#define SAL_ANNOTS_ALL 1     /* all but form fields and links inside the file (see copyable_annot) */
#define SAL_ANNOTS_OBJECTS 2 /* only the objects SalPDF put on the page (text boxes, pictures, shapes) */
#define SAL_ANNOTS_VISIBLE 3 /* what a reader sees: stamps, signatures, text boxes, drawings; form fields become part of
                                the page's content */

/* Note icons, pop-ups, attachments and hidden annotations are no part of what the page says. */
static int visible_annot(fz_context *ctx, pdf_obj *annot)
{
	pdf_obj *subtype = pdf_dict_get(ctx, annot, PDF_NAME(Subtype));
	return pdf_is_dict(ctx, annot) && subtype != PDF_NAME(Link) && subtype != PDF_NAME(Text) && subtype != PDF_NAME(Popup) &&
		subtype != PDF_NAME(FileAttachment) &&
		!(pdf_dict_get_int(ctx, annot, PDF_NAME(F)) & (PDF_ANNOT_IS_INVISIBLE | PDF_ANNOT_IS_HIDDEN | PDF_ANNOT_IS_NO_VIEW));
}

/* Makes form fields (widgets) or the other visible annotations part of the content of their pages. A broken one must not
   stop the copy: the pages themselves are fine. */
static void bake(fz_context *ctx, pdf_document *doc, int widgets)
{
	int i, n = pdf_count_pages(ctx, doc), found = 0;
	for (i = 0; i < n; i++)
	{
		pdf_obj *annots = pdf_dict_get(ctx, pdf_lookup_page_obj(ctx, doc, i), PDF_NAME(Annots));
		int k;
		for (k = pdf_array_len(ctx, annots) - 1; k >= 0; k--)
		{
			pdf_obj *annot = pdf_array_get(ctx, annots, k);
			pdf_obj *subtype = pdf_dict_get(ctx, annot, PDF_NAME(Subtype));
			if ((subtype == PDF_NAME(Widget)) != widgets || subtype == PDF_NAME(Link)) continue;
			if (visible_annot(ctx, annot)) found = 1;
			else pdf_array_delete(ctx, annots, k);
		}
	}
	if (!found) return;
	fz_try(ctx)
		pdf_bake_document(ctx, doc, !widgets, widgets);
	fz_catch(ctx)
	{
		fz_rethrow_if(ctx, FZ_ERROR_SYSTEM);
		fz_report_error(ctx);
	}
}

static int copyable_annot(fz_context *ctx, pdf_obj *annot, int which)
{
	pdf_obj *subtype = pdf_dict_get(ctx, annot, PDF_NAME(Subtype));
	if (!pdf_is_dict(ctx, annot) || subtype == PDF_NAME(Widget)) return 0;
	if (which == SAL_ANNOTS_VISIBLE) return visible_annot(ctx, annot);
	if (which == SAL_ANNOTS_OBJECTS) return pdf_is_string(ctx, pdf_dict_gets(ctx, annot, "SalPDFObject"));
	if (subtype == PDF_NAME(Link))
		return !pdf_dict_get(ctx, annot, PDF_NAME(Dest)) &&
			pdf_dict_get(ctx, pdf_dict_get(ctx, annot, PDF_NAME(A)), PDF_NAME(S)) == PDF_NAME(URI);
	return 1;
}

/* Copies the annotations of page src_page of src (see copyable_annot) onto page dst_page of dst. Each copy gets its
   own objects (a fresh graft map), so a page imported twice does not share annotations. */
static void copy_annots(fz_context *ctx, pdf_document *dst, int dst_page, pdf_document *src, int src_page, int which)
{
	pdf_obj *annots = pdf_dict_get(ctx, pdf_lookup_page_obj(ctx, src, src_page), PDF_NAME(Annots));
	int i, n = pdf_array_len(ctx, annots);
	pdf_graft_map *map = NULL;
	pdf_obj *list = NULL;
	if (n == 0) return;
	fz_var(map);
	fz_var(list);
	fz_try(ctx)
	{
		pdf_obj *page = pdf_lookup_page_obj(ctx, dst, dst_page);
		map = pdf_new_graft_map(ctx, dst);
		list = pdf_new_array(ctx, dst, n);
		for (i = 0; i < n; i++)
		{
			pdf_obj *annot = pdf_array_get(ctx, annots, i), *copy;
			if (!copyable_annot(ctx, annot, which)) continue;
			copy = pdf_graft_mapped_object(ctx, map, annot);
			pdf_array_push_drop(ctx, list, copy);
			pdf_dict_put(ctx, copy, PDF_NAME(P), page);
		}
		if (pdf_array_len(ctx, list) > 0) pdf_dict_put(ctx, page, PDF_NAME(Annots), list);
	}
	fz_always(ctx)
	{
		pdf_drop_graft_map(ctx, map);
		pdf_drop_obj(ctx, list);
	}
	fz_catch(ctx)
		fz_rethrow(ctx);
}

/* Imports page source_page of a snapshot (salpdf_snapshot of another document) at index `to` (-1 = append), with the
   annotations `annots` says (SAL_ANNOTS_*). The snapshot is reopened in this document's context and cached while
   `source_key` stays the same. */
SAL_API int salpdf_import_page(sal_doc *d, unsigned long long source_key, const unsigned char *data, size_t length,
	int source_page, int to, int annots)
{
	fz_context *ctx = d->ctx;
	fz_buffer *buf = NULL;
	fz_stream *stm = NULL;
	int result = SAL_OK;
	if (!sal_require_pdf(d)) return SAL_NOT_PDF;
	fz_var(buf);
	fz_var(stm);
	fz_try(ctx)
	{
		if (!d->import_doc || d->import_key != source_key || d->import_baked != (annots == SAL_ANNOTS_VISIBLE))
		{
			sal_drop_import(d);
			buf = fz_new_buffer_from_copied_data(ctx, data, length);
			stm = fz_open_buffer(ctx, buf);
			d->import_doc = pdf_open_document_with_stream(ctx, stm);
			d->import_map = pdf_new_graft_map(ctx, d->pdf);
			d->import_key = source_key;
			d->import_baked = annots == SAL_ANNOTS_VISIBLE;
			if (d->import_baked) bake(ctx, d->import_doc, 1);
			strip_annot_pages(ctx, d->import_doc);
		}
		pdf_graft_mapped_page(ctx, d->import_map, to, d->import_doc, source_page);
		if (annots != SAL_ANNOTS_NONE)
			copy_annots(ctx, d->pdf, to < 0 ? pdf_count_pages(ctx, d->pdf) - 1 : to, d->import_doc, source_page, annots);
	}
	fz_always(ctx)
	{
		fz_drop_stream(ctx, stm);
		fz_drop_buffer(ctx, buf);
	}
	fz_catch(ctx)
	{
		sal_drop_import(d);
		result = sal_fail(d);
	}
	return result;
}

/* Makes the visible annotations of every page part of its content, as text, pictures and drawings. */
SAL_API int salpdf_bake(sal_doc *d)
{
	fz_context *ctx = d->ctx;
	int result = SAL_OK;
	if (!sal_require_pdf(d)) return SAL_NOT_PDF;
	fz_try(ctx)
		bake(ctx, d->pdf, 0);
	fz_catch(ctx)
		result = sal_fail(d);
	return result;
}

/* ------------------------------------------------------------------------------------------------------------------ */
/* content                                                                                                            */

static pdf_obj *sub_dict(fz_context *ctx, pdf_obj *parent, pdf_obj *key)
{
	pdf_obj *dict = pdf_dict_get(ctx, parent, key);
	return dict ? dict : pdf_dict_put_dict(ctx, parent, key, 2);
}

static void unique_name(fz_context *ctx, pdf_obj *dict, const char *prefix, char *out, size_t size)
{
	int i;
	for (i = 1; ; i++)
	{
		fz_snprintf(out, size, "%s%d", prefix, i);
		if (!pdf_dict_gets(ctx, dict, out)) return;
	}
}

static fz_buffer *ascii_buffer(fz_context *ctx, const char *s)
{
	fz_buffer *buf = fz_new_buffer(ctx, strlen(s) + 1);
	fz_try(ctx)
		fz_append_string(ctx, buf, s);
	fz_catch(ctx)
	{
		fz_drop_buffer(ctx, buf);
		fz_rethrow(ctx);
	}
	return buf;
}

/* The 12 standard Latin faces: family 0 Helvetica, 1 Times, 2 Courier; style SAL_STYLE_BOLD / SAL_STYLE_ITALIC. */
static const char *base14_face(int family, int style)
{
	static const char *const faces[3][4] = {
		{ "Helvetica", "Helvetica-Bold", "Helvetica-Oblique", "Helvetica-BoldOblique" },
		{ "Times-Roman", "Times-Bold", "Times-Italic", "Times-BoldItalic" },
		{ "Courier", "Courier-Bold", "Courier-Oblique", "Courier-BoldOblique" },
	};
	if (family < 0 || family > 2) family = 0;
	return faces[family][((style & SAL_STYLE_BOLD) ? 1 : 0) + ((style & SAL_STYLE_ITALIC) ? 2 : 0)];
}

/* The page's resources, made a direct entry of the page so additions are found there. */
static pdf_obj *page_resources(fz_context *ctx, pdf_obj *page_obj)
{
	pdf_obj *resources = pdf_dict_get_inheritable(ctx, page_obj, PDF_NAME(Resources));
	if (resources)
	{
		pdf_dict_put(ctx, page_obj, PDF_NAME(Resources), resources);
		return resources;
	}
	return pdf_dict_put_dict(ctx, page_obj, PDF_NAME(Resources), 4);
}

/* Wraps the existing content in q/Q, so its graphics state cannot leak, and appends `ops` in a fresh state. */
static void append_content(fz_context *ctx, pdf_document *doc, pdf_obj *page_obj, fz_buffer *ops)
{
	pdf_obj *prefix = NULL, *suffix = NULL, *array = NULL;
	fz_buffer *head = NULL, *tail = NULL;
	fz_var(prefix); fz_var(suffix); fz_var(array); fz_var(head); fz_var(tail);
	fz_try(ctx)
	{
		pdf_obj *contents = pdf_dict_get(ctx, page_obj, PDF_NAME(Contents));
		head = ascii_buffer(ctx, "q\n");
		tail = ascii_buffer(ctx, "Q q\n");
		fz_append_buffer(ctx, tail, ops);
		fz_append_string(ctx, tail, "\nQ\n");
		prefix = pdf_add_stream(ctx, doc, head, NULL, 0);
		suffix = pdf_add_stream(ctx, doc, tail, NULL, 0);
		array = pdf_new_array(ctx, doc, 4);
		pdf_array_push(ctx, array, prefix);
		if (pdf_is_array(ctx, contents))
		{
			int i, n = pdf_array_len(ctx, contents);
			for (i = 0; i < n; i++) pdf_array_push(ctx, array, pdf_array_get(ctx, contents, i));
		}
		else if (contents)
			pdf_array_push(ctx, array, contents);
		pdf_array_push(ctx, array, suffix);
		pdf_dict_put(ctx, page_obj, PDF_NAME(Contents), array);
	}
	fz_always(ctx)
	{
		pdf_drop_obj(ctx, prefix); pdf_drop_obj(ctx, suffix); pdf_drop_obj(ctx, array);
		fz_drop_buffer(ctx, head); fz_drop_buffer(ctx, tail);
	}
	fz_catch(ctx)
		fz_rethrow(ctx);
}

/* WinAnsi code for a character in a standard face: close equivalents for common characters WinAnsi lacks (Word's
   non-breaking hyphen in dates, special spaces, the minus sign), '?' for the rest. */
static int winansi_code(int rune)
{
	int ch = fz_windows_1252_from_unicode(rune);
	if (ch >= 0) return ch;
	switch (rune)
	{
	case 0x2010: case 0x2011: case 0x2012: case 0x2212: case 0x2043: return '-';
	case 0x2007: case 0x2008: case 0x2009: case 0x200A: case 0x202F: case 0x205F: case 0x2002: case 0x2003: return ' ';
	case 0x2044: case 0x2215: return '/';
	case 0x2236: return ':';
	default: return '?';
	}
}

/* Appends text (UTF-8, set in a standard face with WinAnsi encoding, see winansi_code). (x, y) is the
   start of the baseline in points from the top-left corner of the page as displayed; the text is turned `rotation`
   degrees clockwise around that point. */
/* `stretch` widens the letters along the line (1 = as designed). */
SAL_API int salpdf_add_text_styled(sal_doc *d, int page_number, const char *text_utf8, float x, float y, float size,
	float r, float g, float b, float opacity, float rotation, int family, int style, float stretch)
{
	fz_context *ctx = d->ctx;
	pdf_page *page = NULL;
	pdf_obj *font = NULL, *gs = NULL;
	fz_buffer *ops = NULL;
	int result = SAL_OK;
	if (!sal_require_pdf(d)) return SAL_NOT_PDF;
	fz_var(page); fz_var(font); fz_var(gs); fz_var(ops);
	fz_try(ctx)
	{
		pdf_document *doc = d->pdf;
		pdf_obj *page_obj = pdf_lookup_page_obj(ctx, doc, page_number);
		pdf_obj *resources;
		fz_rect mediabox;
		fz_matrix ctm, tm;
		float c = cosf(rotation * FZ_PI / 180), sn = sinf(rotation * FZ_PI / 180);
		char font_name[32], gs_name[32];
		const char *s = text_utf8;

		page = pdf_load_page(ctx, doc, page_number);
		pdf_page_transform(ctx, page, &mediabox, &ctm);
		/* Text space (y up) -> displayed page (y down, rotated clockwise) -> PDF user space. */
		tm = fz_concat(fz_make_matrix(c * stretch, sn * stretch, sn, -c, x, y), fz_invert_matrix(ctm));
		resources = page_resources(ctx, page_obj);

		font = pdf_add_new_dict(ctx, doc, 4);
		pdf_dict_put(ctx, font, PDF_NAME(Type), PDF_NAME(Font));
		pdf_dict_put(ctx, font, PDF_NAME(Subtype), PDF_NAME(Type1));
		pdf_dict_put_name(ctx, font, PDF_NAME(BaseFont), base14_face(family, style));
		pdf_dict_put(ctx, font, PDF_NAME(Encoding), PDF_NAME(WinAnsiEncoding));
		unique_name(ctx, sub_dict(ctx, resources, PDF_NAME(Font)), "SalF", font_name, sizeof font_name);
		pdf_dict_puts(ctx, sub_dict(ctx, resources, PDF_NAME(Font)), font_name, font);

		gs = pdf_new_dict(ctx, doc, 2);
		pdf_dict_put_real(ctx, gs, PDF_NAME(ca), opacity);
		pdf_dict_put_real(ctx, gs, PDF_NAME(CA), opacity);
		unique_name(ctx, sub_dict(ctx, resources, PDF_NAME(ExtGState)), "SalGS", gs_name, sizeof gs_name);
		pdf_dict_puts(ctx, sub_dict(ctx, resources, PDF_NAME(ExtGState)), gs_name, gs);

		ops = fz_new_buffer(ctx, 256);
		fz_append_printf(ctx, ops, "/%s gs %g %g %g rg BT /%s %g Tf %g %g %g %g %g %g Tm (", gs_name, r, g, b, font_name,
			size, tm.a, tm.b, tm.c, tm.d, tm.e, tm.f);
		while (*s)
		{
			int rune, ch;
			s += fz_chartorune(&rune, s);
			ch = winansi_code(rune);
			if (ch == '(' || ch == ')' || ch == '\\') fz_append_printf(ctx, ops, "\\%c", ch);
			else if (ch >= 32 && ch < 127) fz_append_byte(ctx, ops, ch);
			else
			{
				/* octal by hand: fz_append_printf has no %o and would write it out */
				fz_append_byte(ctx, ops, '\\');
				fz_append_byte(ctx, ops, '0' + ((ch >> 6) & 7));
				fz_append_byte(ctx, ops, '0' + ((ch >> 3) & 7));
				fz_append_byte(ctx, ops, '0' + (ch & 7));
			}
		}
		fz_append_string(ctx, ops, ") Tj ET");
		append_content(ctx, doc, page_obj, ops);
	}
	fz_always(ctx)
	{
		pdf_drop_obj(ctx, font); pdf_drop_obj(ctx, gs);
		fz_drop_buffer(ctx, ops);
		fz_drop_page(ctx, (fz_page *)page);
	}
	fz_catch(ctx)
		result = sal_fail(d);
	return result;
}

/* Helvetica text; see salpdf_add_text_styled. */
SAL_API int salpdf_add_text(sal_doc *d, int page_number, const char *text_utf8, float x, float y, float size,
	float r, float g, float b, float opacity, float rotation)
{
	return salpdf_add_text_styled(d, page_number, text_utf8, x, y, size, r, g, b, opacity, rotation, 0, 0, 1);
}

/* Fills a rectangle (points, top-left origin of the page as displayed) with an opaque colour. */
SAL_API int salpdf_add_rect(sal_doc *d, int page_number, float x0, float y0, float x1, float y1, float r, float g, float b)
{
	fz_context *ctx = d->ctx;
	pdf_page *page = NULL;
	fz_buffer *ops = NULL;
	int result = SAL_OK;
	if (!sal_require_pdf(d)) return SAL_NOT_PDF;
	fz_var(page); fz_var(ops);
	fz_try(ctx)
	{
		fz_rect mediabox, area;
		fz_matrix ctm;
		page = pdf_load_page(ctx, d->pdf, page_number);
		pdf_page_transform(ctx, page, &mediabox, &ctm);
		area = fz_transform_rect(fz_make_rect(x0, y0, x1, y1), fz_invert_matrix(ctm));
		ops = fz_new_buffer(ctx, 128);
		fz_append_printf(ctx, ops, "%g %g %g rg %g %g %g %g re f", r, g, b,
			area.x0, area.y0, area.x1 - area.x0, area.y1 - area.y0);
		append_content(ctx, d->pdf, pdf_lookup_page_obj(ctx, d->pdf, page_number), ops);
	}
	fz_always(ctx)
	{
		fz_drop_buffer(ctx, ops);
		fz_drop_page(ctx, (fz_page *)page);
	}
	fz_catch(ctx)
		result = sal_fail(d);
	return result;
}

/* Draws an RGB picture (rgb: width x height x 3 bytes, rows top to bottom) over the page, filling the rectangle
   (points, page as displayed, top-left origin) on top of the content. The picture keeps the orientation it has on
   screen whatever the page's /Rotate. Used by area edits (erase, paste, move). */
SAL_API int salpdf_add_image(sal_doc *d, int page_number, float x0, float y0, float x1, float y1,
	const unsigned char *rgb, int width, int height)
{
	fz_context *ctx = d->ctx;
	pdf_page *page = NULL;
	fz_pixmap *pix = NULL;
	fz_image *image = NULL;
	pdf_obj *image_ref = NULL;
	fz_buffer *ops = NULL;
	int result = SAL_OK;
	if (!sal_require_pdf(d)) return SAL_NOT_PDF;
	if (!rgb || width <= 0 || height <= 0 || x1 <= x0 || y1 <= y0)
	{
		sal_set_error(d, "empty image or rectangle");
		return SAL_ERROR;
	}
	fz_var(page); fz_var(pix); fz_var(image); fz_var(image_ref); fz_var(ops);
	fz_try(ctx)
	{
		fz_rect mediabox;
		fz_matrix ctm, m;
		pdf_obj *page_obj, *xobjects;
		char name[32];
		int y;
		page = pdf_load_page(ctx, d->pdf, page_number);
		pdf_page_transform(ctx, page, &mediabox, &ctm);
		pix = fz_new_pixmap(ctx, fz_device_rgb(ctx), width, height, NULL, 0);
		for (y = 0; y < height; y++)
			memcpy(pix->samples + (size_t)y * pix->stride, rgb + (size_t)y * width * 3, (size_t)width * 3);
		image = fz_new_image_from_pixmap(ctx, pix, NULL);
		image_ref = pdf_add_image(ctx, d->pdf, image);
		page_obj = pdf_lookup_page_obj(ctx, d->pdf, page_number);
		xobjects = sub_dict(ctx, page_resources(ctx, page_obj), PDF_NAME(XObject));
		unique_name(ctx, xobjects, "SalArea", name, sizeof name);
		pdf_dict_puts(ctx, xobjects, name, image_ref);
		/* The unit square of the image, its first row on top, onto the rectangle on screen, then into PDF space. */
		m = fz_concat(fz_make_matrix(x1 - x0, 0, 0, -(y1 - y0), x0, y1), fz_invert_matrix(ctm));
		ops = fz_new_buffer(ctx, 96);
		fz_append_printf(ctx, ops, "%g %g %g %g %g %g cm /%s Do", m.a, m.b, m.c, m.d, m.e, m.f, name);
		append_content(ctx, d->pdf, page_obj, ops);
	}
	fz_always(ctx)
	{
		fz_drop_buffer(ctx, ops);
		pdf_drop_obj(ctx, image_ref);
		fz_drop_image(ctx, image);
		fz_drop_pixmap(ctx, pix);
		fz_drop_page(ctx, (fz_page *)page);
	}
	fz_catch(ctx)
		result = sal_fail(d);
	return result;
}

/* Width in points of text_utf8 set in the standard face (family, style) at `size`, measured exactly as
   salpdf_add_text_styled writes it. */
SAL_API int salpdf_text_width_styled(sal_doc *d, const char *text_utf8, float size, int family, int style, float *width)
{
	fz_context *ctx = d->ctx;
	fz_font *font = NULL;
	int result = SAL_OK;
	fz_var(font);
	fz_try(ctx)
	{
		const char *s = text_utf8;
		float w = 0;
		font = fz_new_base14_font(ctx, base14_face(family, style));
		while (*s)
		{
			int rune;
			s += fz_chartorune(&rune, s);
			rune = fz_unicode_from_windows_1252[winansi_code(rune) & 0xFF];
			w += fz_advance_glyph(ctx, font, fz_encode_character(ctx, font, rune), 0);
		}
		*width = w * size;
	}
	fz_always(ctx)
		fz_drop_font(ctx, font);
	fz_catch(ctx)
		result = sal_fail(d);
	return result;
}

/* Where text_utf8 in the standard face has ink, for size 1 and the pen starting at 0,0 on the baseline (y up). */
SAL_API int salpdf_text_ink_styled(sal_doc *d, const char *text_utf8, int family, int style, float *x0, float *y0, float *x1, float *y1)
{
	fz_context *ctx = d->ctx;
	fz_font *font = NULL;
	int result = SAL_OK;
	fz_var(font);
	fz_try(ctx)
	{
		const char *s = text_utf8;
		fz_rect ink = fz_empty_rect;
		float w = 0;
		font = fz_new_base14_font(ctx, base14_face(family, style));
		while (*s)
		{
			int rune, gid;
			s += fz_chartorune(&rune, s);
			gid = fz_encode_character(ctx, font, fz_unicode_from_windows_1252[winansi_code(rune) & 0xFF]);
			if (rune != ' ') ink = fz_union_rect(ink, fz_bound_glyph(ctx, font, gid, fz_translate(w, 0)));
			w += fz_advance_glyph(ctx, font, gid, 0);
		}
		*x0 = ink.x0; *y0 = ink.y0; *x1 = ink.x1; *y1 = ink.y1;
	}
	fz_always(ctx)
		fz_drop_font(ctx, font);
	fz_catch(ctx)
		result = sal_fail(d);
	return result;
}

/* Helvetica width; see salpdf_text_width_styled. */
SAL_API int salpdf_text_width(sal_doc *d, const char *text_utf8, float size, int style, float *width)
{
	return salpdf_text_width_styled(d, text_utf8, size, 0, style, width);
}

/* ------------------------------------------------------------------------------------------------------------------ */
/* text in the page's own fonts                                                                                       */

#define SAL_MAX_SET_FONTS 128

/* An embedded font of a page and the glyph its text uses for each character. */
typedef struct
{
	fz_font *font;
	int count, cap;
	int *ucs;
	int *gid;
} sal_font_map;

typedef struct
{
	int count;
	sal_font_map fonts[SAL_MAX_SET_FONTS];
} sal_fontset;

typedef struct
{
	fz_device super;
	sal_fontset *set;
} sal_font_device;

/* Fonts that can be embedded again: real font programs, not substitutes, not Type 3, not the built-in standard faces. */
static int reusable_font(fz_context *ctx, fz_font *font)
{
	unsigned char *data;
	int size;
	if (!font || !font->buffer || !fz_font_ft_face(ctx, font) || font->flags.ft_substitute) return 0;
	fz_buffer_storage(ctx, font->buffer, &data);
	return fz_lookup_base14_font(ctx, pdf_clean_font_name(fz_font_name(ctx, font)), &size) != data;
}

static int map_glyph(const sal_font_map *map, int ucs)
{
	int i;
	for (i = 0; i < map->count; i++)
		if (map->ucs[i] == ucs) return map->gid[i];
	return -1;
}

static void collect_text(fz_context *ctx, sal_fontset *set, const fz_text *text)
{
	const fz_text_span *span;
	for (span = text->head; span; span = span->next)
	{
		sal_font_map *map = NULL;
		int i;
		if (span->wmode || !reusable_font(ctx, span->font)) continue;
		for (i = 0; i < set->count; i++)
			if (set->fonts[i].font == span->font) map = &set->fonts[i];
		if (!map)
		{
			if (set->count >= SAL_MAX_SET_FONTS) continue;
			map = &set->fonts[set->count++];
			map->font = fz_keep_font(ctx, span->font);
		}
		for (i = 0; i < span->len; i++)
		{
			const fz_text_item *item = &span->items[i];
			if (item->ucs <= 0 || item->gid <= 0 || map_glyph(map, item->ucs) >= 0) continue;
			if (map->count == map->cap)
			{
				int cap = map->cap ? map->cap * 2 : 64;
				map->ucs = fz_realloc_array(ctx, map->ucs, cap, int);
				map->gid = fz_realloc_array(ctx, map->gid, cap, int);
				map->cap = cap;
			}
			map->ucs[map->count] = item->ucs;
			map->gid[map->count] = item->gid;
			map->count++;
		}
	}
}

static void font_fill_text(fz_context *ctx, fz_device *dev, const fz_text *text, fz_matrix ctm, fz_colorspace *cs,
	const float *color, float alpha, fz_color_params cp)
{
	(void)ctm; (void)cs; (void)color; (void)alpha; (void)cp;
	collect_text(ctx, ((sal_font_device *)dev)->set, text);
}

static void font_stroke_text(fz_context *ctx, fz_device *dev, const fz_text *text, const fz_stroke_state *stroke,
	fz_matrix ctm, fz_colorspace *cs, const float *color, float alpha, fz_color_params cp)
{
	(void)stroke; (void)ctm; (void)cs; (void)color; (void)alpha; (void)cp;
	collect_text(ctx, ((sal_font_device *)dev)->set, text);
}

static void font_clip_text(fz_context *ctx, fz_device *dev, const fz_text *text, fz_matrix ctm, fz_rect scissor)
{
	(void)ctm; (void)scissor;
	collect_text(ctx, ((sal_font_device *)dev)->set, text);
}

/* The embedded fonts of a page's text and the characters each one has on the page. Free with salpdf_fontset_drop. */
SAL_API sal_fontset *salpdf_page_fonts(sal_doc *d, int page_number)
{
	fz_context *ctx = d->ctx;
	fz_page *page = NULL;
	sal_font_device *dev = NULL;
	sal_fontset *set = NULL;
	fz_var(page); fz_var(dev); fz_var(set);
	fz_try(ctx)
	{
		set = fz_malloc_struct(ctx, sal_fontset);
		page = fz_load_page(ctx, d->doc, page_number);
		dev = fz_new_derived_device(ctx, sal_font_device);
		dev->set = set;
		dev->super.fill_text = font_fill_text;
		dev->super.stroke_text = font_stroke_text;
		dev->super.clip_text = font_clip_text;
		fz_run_page(ctx, page, &dev->super, fz_identity, NULL);
		fz_close_device(ctx, &dev->super);
	}
	fz_always(ctx)
	{
		fz_drop_device(ctx, &dev->super);
		fz_drop_page(ctx, page);
	}
	fz_catch(ctx)
	{
		if (set)
		{
			int i;
			for (i = 0; i < set->count; i++)
			{
				fz_drop_font(ctx, set->fonts[i].font);
				fz_free(ctx, set->fonts[i].ucs);
				fz_free(ctx, set->fonts[i].gid);
			}
			fz_free(ctx, set);
		}
		sal_set_error(d, fz_caught_message(ctx));
		return NULL;
	}
	return set;
}

SAL_API void salpdf_fontset_drop(sal_doc *d, sal_fontset *set)
{
	int i;
	if (!set) return;
	for (i = 0; i < set->count; i++)
	{
		fz_drop_font(d->ctx, set->fonts[i].font);
		fz_free(d->ctx, set->fonts[i].ucs);
		fz_free(d->ctx, set->fonts[i].gid);
	}
	fz_free(d->ctx, set);
}

/* A font name without a subset tag ("ABCDEF+Calibri" -> "Calibri"). */
static const char *untagged(const char *name)
{
	int i;
	for (i = 0; i < 6; i++)
		if (name[i] < 'A' || name[i] > 'Z') return name;
	return name[6] == '+' ? name + 7 : name;
}

/* The font named `name` (as salpdf_stext reports it, with or without its subset tag) that has a glyph on the page for every character of `text`
   (spaces may be missing: they are then left as gaps of a quarter em). NULL when there is none. */
static const sal_font_map *font_for_text(fz_context *ctx, const sal_fontset *set, const char *name, const char *text)
{
	int i;
	for (i = 0; i < set->count; i++)
	{
		const sal_font_map *map = &set->fonts[i];
		const char *s = text;
		int ok = 1;
		if (strcmp(untagged(fz_font_name(ctx, map->font)), untagged(name)) != 0) continue;
		while (*s && ok)
		{
			int rune;
			s += fz_chartorune(&rune, s);
			if (rune != ' ' && map_glyph(map, rune) < 0) ok = 0;
		}
		if (ok) return map;
	}
	return NULL;
}

#define SAL_GAP_SPACE 0.25f

/* Width in points of `text` at `size` in the page font `name`; SAL_NO_FONT when that font lacks a character. */
SAL_API int salpdf_font_text_width(sal_doc *d, sal_fontset *set, const char *name, const char *text_utf8, float size, float *width)
{
	fz_context *ctx = d->ctx;
	int result = SAL_OK;
	fz_try(ctx)
	{
		const sal_font_map *map = font_for_text(ctx, set, name, text_utf8);
		const char *s = text_utf8;
		float w = 0;
		if (!map)
			result = SAL_NO_FONT;
		else
		{
			while (*s)
			{
				int rune, gid;
				s += fz_chartorune(&rune, s);
				gid = map_glyph(map, rune);
				w += gid < 0 ? SAL_GAP_SPACE : fz_advance_glyph(ctx, map->font, gid, 0);
			}
			*width = w * size;
		}
	}
	fz_catch(ctx)
		result = sal_fail(d);
	return result;
}

/* As salpdf_text_ink_styled, in the font `name` of `set`; SAL_NO_FONT when that font lacks a character. */
SAL_API int salpdf_font_text_ink(sal_doc *d, sal_fontset *set, const char *name, const char *text_utf8, float *x0, float *y0, float *x1, float *y1)
{
	fz_context *ctx = d->ctx;
	int result = SAL_OK;
	fz_try(ctx)
	{
		const sal_font_map *map = font_for_text(ctx, set, name, text_utf8);
		const char *s = text_utf8;
		fz_rect ink = fz_empty_rect;
		float w = 0;
		if (!map)
			result = SAL_NO_FONT;
		while (map && *s)
		{
			int rune, gid;
			s += fz_chartorune(&rune, s);
			gid = map_glyph(map, rune);
			if (gid >= 0 && rune != ' ') ink = fz_union_rect(ink, fz_bound_glyph(ctx, map->font, gid, fz_translate(w, 0)));
			w += gid < 0 ? SAL_GAP_SPACE : fz_advance_glyph(ctx, map->font, gid, 0);
		}
		*x0 = ink.x0; *y0 = ink.y0; *x1 = ink.x1; *y1 = ink.y1;
	}
	fz_catch(ctx)
		result = sal_fail(d);
	return result;
}

/* Adds the glyphs of `text_utf8` from a font file (one face) to `set` under `name`, after the page's own fonts. Only those
   glyphs are kept, so that is all a document embeds. SAL_NO_FONT when the file lacks one of the characters. */
SAL_API int salpdf_fontset_add_file(sal_doc *d, sal_fontset *set, const char *name, const unsigned char *data, size_t length,
	const char *text_utf8)
{
	fz_context *ctx = d->ctx;
	fz_font *whole = NULL;
	fz_buffer *file = NULL, *part = NULL;
	sal_font_map map = { 0 };
	int *gids = NULL;
	int result = SAL_OK;
	fz_var(whole); fz_var(file); fz_var(part); fz_var(map); fz_var(gids);
	fz_try(ctx)
	{
		const char *s = text_utf8;
		int i, j, n = 0, cap = (int)strlen(text_utf8) + 2;
		if (set->count >= SAL_MAX_SET_FONTS)
		{
			result = SAL_NO_FONT;
			break;
		}
		file = fz_new_buffer_from_copied_data(ctx, data, length);
		whole = fz_new_font_from_buffer(ctx, name, file, 0, 1);
		map.ucs = fz_malloc_array(ctx, cap, int);
		map.gid = fz_malloc_array(ctx, cap, int);
		map.cap = cap;
		gids = fz_malloc_array(ctx, cap, int);
		gids[n++] = 0;
		while (*s && result == SAL_OK)
		{
			int rune, gid;
			s += fz_chartorune(&rune, s);
			if (map_glyph(&map, rune) >= 0) continue;
			gid = fz_encode_character(ctx, whole, rune);
			if (gid <= 0)
			{
				if (rune != ' ') result = SAL_NO_FONT;
				continue;
			}
			map.ucs[map.count] = rune;
			map.gid[map.count++] = gid;
			for (i = 0; i < n && gids[i] != gid; i++) ;
			if (i == n) gids[n++] = gid;
		}
		if (result != SAL_OK) break;
		/* in ascending order, as the subsetter expects them */
		for (i = 1; i < n; i++)
		{
			int gid = gids[i];
			for (j = i; j > 0 && gids[j - 1] > gid; j--) gids[j] = gids[j - 1];
			gids[j] = gid;
		}
		part = fz_subset_ttf_for_gids(ctx, file, gids, n, 0, 1);
		map.font = fz_new_font_from_buffer(ctx, name, part, 0, 1);
		set->fonts[set->count++] = map;
		memset(&map, 0, sizeof map);
	}
	fz_always(ctx)
	{
		fz_free(ctx, gids);
		fz_free(ctx, map.ucs);
		fz_free(ctx, map.gid);
		fz_drop_font(ctx, whole);
		fz_drop_buffer(ctx, part);
		fz_drop_buffer(ctx, file);
	}
	fz_catch(ctx)
		result = sal_fail(d);
	return result;
}

/* Like salpdf_add_text_styled (opaque, not rotated) in the page font `name` from `set`, embedded again as a Type 0
   font with the glyphs the page used. SAL_NO_FONT, writing nothing, when that font lacks a character of the text. */
SAL_API int salpdf_add_text_font(sal_doc *d, int page_number, sal_fontset *set, const char *name, const char *text_utf8,
	float x, float y, float size, float r, float g, float b, float stretch)
{
	fz_context *ctx = d->ctx;
	pdf_page *page = NULL;
	pdf_obj *shared = NULL, *font = NULL, *descendants = NULL, *to_unicode = NULL;
	fz_buffer *ops = NULL, *cmap = NULL;
	int result = SAL_OK;
	if (!sal_require_pdf(d)) return SAL_NOT_PDF;
	fz_var(page); fz_var(shared); fz_var(font); fz_var(descendants); fz_var(to_unicode); fz_var(ops); fz_var(cmap);
	fz_try(ctx)
	{
		pdf_document *doc = d->pdf;
		const sal_font_map *map = font_for_text(ctx, set, name, text_utf8);
		pdf_obj *page_obj, *resources;
		fz_rect mediabox;
		fz_matrix ctm, tm;
		char font_name[32];
		const char *s = text_utf8;
		int i, open = 0;
		if (!map)
		{
			result = SAL_NO_FONT;
			break;
		}
		page_obj = pdf_lookup_page_obj(ctx, doc, page_number);
		page = pdf_load_page(ctx, doc, page_number);
		pdf_page_transform(ctx, page, &mediabox, &ctm);
		tm = fz_concat(fz_make_matrix(stretch, 0, 0, -1, x, y), fz_invert_matrix(ctm));
		resources = page_resources(ctx, page_obj);

		/* The font program is embedded once per document (MuPDF keeps it as a resource); this page gets its own
		   Type 0 font over it whose ToUnicode maps exactly the glyphs the page used, so the new text can be found,
		   selected and copied like the original. */
		shared = pdf_add_cid_font(ctx, doc, map->font);
		font = pdf_add_new_dict(ctx, doc, 6);
		pdf_dict_put(ctx, font, PDF_NAME(Type), PDF_NAME(Font));
		pdf_dict_put(ctx, font, PDF_NAME(Subtype), PDF_NAME(Type0));
		pdf_dict_put(ctx, font, PDF_NAME(BaseFont), pdf_dict_get(ctx, shared, PDF_NAME(BaseFont)));
		pdf_dict_put(ctx, font, PDF_NAME(Encoding), PDF_NAME(Identity_H));
		descendants = pdf_new_array(ctx, doc, 1);
		pdf_array_push(ctx, descendants, pdf_array_get(ctx, pdf_dict_get(ctx, shared, PDF_NAME(DescendantFonts)), 0));
		pdf_dict_put(ctx, font, PDF_NAME(DescendantFonts), descendants);
		cmap = fz_new_buffer(ctx, 256 + map->count * 16);
		fz_append_string(ctx, cmap, "/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n"
			"/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n/CMapName /Adobe-Identity-UCS def\n"
			"/CMapType 2 def\n1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n");
		for (i = 0; i < map->count; i += 100)
		{
			int j, n = fz_mini(100, map->count - i);
			fz_append_printf(ctx, cmap, "%d beginbfchar\n", n);
			for (j = i; j < i + n; j++)
			{
				int u = map->ucs[j];
				if (u > 0xFFFF)
					fz_append_printf(ctx, cmap, "<%04x> <%04x%04x>\n", map->gid[j],
						0xD800 + ((u - 0x10000) >> 10), 0xDC00 + ((u - 0x10000) & 0x3FF));
				else
					fz_append_printf(ctx, cmap, "<%04x> <%04x>\n", map->gid[j], u);
			}
			fz_append_string(ctx, cmap, "endbfchar\n");
		}
		fz_append_string(ctx, cmap, "endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n");
		to_unicode = pdf_add_stream(ctx, doc, cmap, NULL, 0);
		pdf_dict_put(ctx, font, PDF_NAME(ToUnicode), to_unicode);
		unique_name(ctx, sub_dict(ctx, resources, PDF_NAME(Font)), "SalP", font_name, sizeof font_name);
		pdf_dict_puts(ctx, sub_dict(ctx, resources, PDF_NAME(Font)), font_name, font);

		ops = fz_new_buffer(ctx, 256);
		fz_append_printf(ctx, ops, "%g %g %g rg BT /%s %g Tf %g %g %g %g %g %g Tm [", r, g, b, font_name, size,
			tm.a, tm.b, tm.c, tm.d, tm.e, tm.f);
		while (*s)
		{
			int rune, gid;
			s += fz_chartorune(&rune, s);
			gid = map_glyph(map, rune);
			if (gid < 0)
			{
				if (open) fz_append_byte(ctx, ops, '>');
				fz_append_printf(ctx, ops, " %g ", -SAL_GAP_SPACE * 1000);
				open = 0;
				continue;
			}
			if (!open) fz_append_byte(ctx, ops, '<');
			fz_append_printf(ctx, ops, "%04x", gid);
			open = 1;
		}
		if (open) fz_append_byte(ctx, ops, '>');
		fz_append_string(ctx, ops, "] TJ ET");
		append_content(ctx, doc, page_obj, ops);
	}
	fz_always(ctx)
	{
		pdf_drop_obj(ctx, shared); pdf_drop_obj(ctx, font); pdf_drop_obj(ctx, descendants); pdf_drop_obj(ctx, to_unicode);
		fz_drop_buffer(ctx, ops); fz_drop_buffer(ctx, cmap);
		fz_drop_page(ctx, (fz_page *)page);
	}
	fz_catch(ctx)
		result = sal_fail(d);
	return result;
}

/* Replaces a page by an image of itself (content, annotations and any added text) rendered at `dpi`, keeping its
   displayed size. Nothing of the original page remains, so text can no longer be selected or removed. */
SAL_API int salpdf_flatten_page(sal_doc *d, int page_number, float dpi)
{
	fz_context *ctx = d->ctx;
	fz_page *page = NULL;
	fz_pixmap *pix = NULL;
	fz_image *image = NULL;
	pdf_obj *resources = NULL, *image_ref = NULL, *new_page = NULL;
	fz_buffer *contents = NULL;
	int result = SAL_OK;
	if (!sal_require_pdf(d)) return SAL_NOT_PDF;
	fz_var(page); fz_var(pix); fz_var(image); fz_var(resources); fz_var(image_ref); fz_var(new_page); fz_var(contents);
	fz_try(ctx)
	{
		pdf_document *doc = d->pdf;
		fz_rect bounds;
		float w, h;
		page = fz_load_page(ctx, d->doc, page_number);
		bounds = fz_bound_page(ctx, page);
		w = bounds.x1 - bounds.x0;
		h = bounds.y1 - bounds.y0;
		pix = fz_new_pixmap_from_page(ctx, page, fz_scale(dpi / 72, dpi / 72), fz_device_rgb(ctx), 0);
		fz_drop_page(ctx, page);
		page = NULL;

		image = fz_new_image_from_pixmap(ctx, pix, NULL);
		image_ref = pdf_add_image(ctx, doc, image);
		resources = pdf_new_dict(ctx, doc, 1);
		pdf_dict_puts(ctx, sub_dict(ctx, resources, PDF_NAME(XObject)), "SalIm1", image_ref);
		contents = fz_new_buffer(ctx, 64);
		fz_append_printf(ctx, contents, "q %g 0 0 %g 0 0 cm /SalIm1 Do Q\n", w, h);
		new_page = pdf_add_page(ctx, doc, fz_make_rect(0, 0, w, h), 0, resources, contents);
		pdf_insert_page(ctx, doc, page_number, new_page);
		pdf_delete_page(ctx, doc, page_number + 1);
	}
	fz_always(ctx)
	{
		fz_drop_page(ctx, page);
		fz_drop_pixmap(ctx, pix);
		fz_drop_image(ctx, image);
		pdf_drop_obj(ctx, resources);
		pdf_drop_obj(ctx, image_ref);
		pdf_drop_obj(ctx, new_page);
		fz_drop_buffer(ctx, contents);
	}
	fz_catch(ctx)
		result = sal_fail(d);
	return result;
}

/* True redaction. mode 0: removes text under the area, pixelates covered image parts and draws a black box.
   mode 1: removes only the text (images, line art and the background stay; no box), to replace it with new text.
   mode 2: removes what an area edit covers (text, the covered image pixels, line art lying wholly inside), no box:
           the caller then draws the area's new picture over it (salpdf_add_image).
   mode 3: removes only the covered image pixels: words that are part of a picture, before new text replaces them. */
SAL_API int salpdf_redact_mode(sal_doc *d, int page_number, float x0, float y0, float x1, float y1, int mode)
{
	fz_context *ctx = d->ctx;
	pdf_page *page = NULL;
	pdf_annot *annot = NULL;
	int result = SAL_OK;
	if (!sal_require_pdf(d)) return SAL_NOT_PDF;
	fz_var(page);
	fz_var(annot);
	fz_try(ctx)
	{
		pdf_redact_options options = { 0 };
		page = pdf_load_page(ctx, d->pdf, page_number);
		annot = pdf_create_annot(ctx, page, PDF_ANNOT_REDACT);
		pdf_set_annot_rect(ctx, annot, fz_make_rect(x0, y0, x1, y1));
		options.black_boxes = mode == 0;
		options.image_method = mode == 1 ? PDF_REDACT_IMAGE_NONE : PDF_REDACT_IMAGE_PIXELS;
		options.line_art = mode == 2 ? PDF_REDACT_LINE_ART_REMOVE_IF_COVERED : PDF_REDACT_LINE_ART_NONE;
		options.text = mode == 3 ? PDF_REDACT_TEXT_NONE : PDF_REDACT_TEXT_REMOVE;
		pdf_redact_page(ctx, d->pdf, page, &options);
	}
	fz_always(ctx)
	{
		pdf_drop_annot(ctx, annot);
		fz_drop_page(ctx, (fz_page *)page);
	}
	fz_catch(ctx)
		result = sal_fail(d);
	return result;
}

SAL_API int salpdf_redact(sal_doc *d, int page_number, float x0, float y0, float x1, float y1)
{
	return salpdf_redact_mode(d, page_number, x0, y0, x1, y1, 0);
}

struct glyph_filter
{
	const float *boxes;
	int count;
	fz_matrix to_page;
};

/* Removes a glyph when its pen position (origin) lies in one of the boxes. A redaction compares boxes as high as the
   font's ascender and descender instead, which in some fonts (Cambria) reach over the lines above and below. */
static int filter_glyph(fz_context *ctx, void *opaque, int *ucs, int ucs_len, fz_matrix trm, fz_matrix ctm, fz_rect bbox, int tr, float ca, float CA)
{
	struct glyph_filter *f = opaque;
	fz_matrix m = fz_concat(fz_concat(trm, ctm), f->to_page);
	int i;
	for (i = 0; i < f->count; i++)
	{
		const float *b = f->boxes + i * 4;
		if (m.e >= b[0] && m.f >= b[1] && m.e <= b[2] && m.f <= b[3]) return 1;
	}
	return 0;
}

/* Removes the glyphs whose origin lies in one of `count` boxes (x0, y0, x1, y1 each; points, page as displayed) and
   nothing else: other text, images, line art, links and annotations stay. */
SAL_API int salpdf_remove_glyphs(sal_doc *d, int page_number, const float *boxes, int count)
{
	fz_context *ctx = d->ctx;
	pdf_page *page = NULL;
	int result = SAL_OK;
	if (!sal_require_pdf(d)) return SAL_NOT_PDF;
	fz_var(page);
	fz_try(ctx)
	{
		struct glyph_filter state = { boxes, count, fz_identity };
		pdf_sanitize_filter_options sanitize = { 0 };
		pdf_filter_options options = { 0 };
		pdf_filter_factory list[2] = { { 0 }, { 0 } };
		fz_rect mediabox;
		page = pdf_load_page(ctx, d->pdf, page_number);
		pdf_page_transform(ctx, page, &mediabox, &state.to_page);
		sanitize.opaque = &state;
		sanitize.text_filter = filter_glyph;
		list[0].filter = pdf_new_sanitize_filter;
		list[0].options = &sanitize;
		options.instance_forms = 1;
		options.ascii = 1;
		options.opaque = &state;
		options.filters = list;
		pdf_filter_page_contents(ctx, d->pdf, page, &options);
		d->pdf->redacted = 1;
	}
	fz_always(ctx)
		fz_drop_page(ctx, (fz_page *)page);
	fz_catch(ctx)
		result = sal_fail(d);
	return result;
}

/* ------------------------------------------------------------------------------------------------------------------ */
/* inserted objects: text boxes, images and shapes, kept as annotations so that SalPDF can edit them again           */

/* The SalPDF description of an object (JSON, a text string) in its annotation; it marks the annotation as an object. */
#define SAL_OBJECT_KEY "SalPDFObject"

static int is_object(fz_context *ctx, pdf_obj *annot)
{
	return pdf_is_string(ctx, pdf_dict_gets(ctx, annot, SAL_OBJECT_KEY));
}

static pdf_annot *find_object(fz_context *ctx, pdf_page *page, const char *name)
{
	pdf_annot *annot;
	if (!name || !*name) return NULL;
	for (annot = pdf_first_annot(ctx, page); annot; annot = pdf_next_annot(ctx, annot))
	{
		pdf_obj *obj = pdf_annot_obj(ctx, annot);
		if (is_object(ctx, obj) && !strcmp(pdf_dict_get_text_string(ctx, obj, PDF_NAME(NM)), name))
			return annot;
	}
	return NULL;
}

/* Fonts for salpdf_put_object and salpdf_measure_story, under the names the style sheet gives them
   (@font-face { src: url("f0.ttf") }). The data is copied. */
SAL_API fz_archive *salpdf_fonts_new(sal_doc *d)
{
	fz_archive *fonts = NULL;
	fz_try(d->ctx)
		fonts = fz_new_tree_archive(d->ctx, NULL);
	fz_catch(d->ctx)
		sal_set_error(d, fz_caught_message(d->ctx));
	return fonts;
}

SAL_API int salpdf_fonts_add(sal_doc *d, fz_archive *fonts, const char *name, const unsigned char *data, size_t length)
{
	int result = SAL_OK;
	fz_try(d->ctx)
		fz_tree_archive_add_data(d->ctx, fonts, name, data, length);
	fz_catch(d->ctx)
		result = sal_fail(d);
	return result;
}

SAL_API void salpdf_fonts_drop(sal_doc *d, fz_archive *fonts)
{
	fz_drop_archive(d->ctx, fonts);
}

/* Lays `html` (with the user style sheet `css` and `fonts`) out in `where` and draws it on `dev` when given. Returns
   the height it takes from the top of `where`. */
static float lay_out_story(fz_context *ctx, const char *html, const char *css, fz_archive *fonts, fz_rect where,
	fz_device *dev)
{
	fz_buffer *buf = NULL;
	fz_story *story = NULL;
	float used = 0;
	fz_var(buf);
	fz_var(story);
	fz_try(ctx)
	{
		fz_rect filled = fz_empty_rect;
		buf = fz_new_buffer_from_copied_data(ctx, (const unsigned char *)html, strlen(html));
		story = fz_new_story(ctx, buf, css, 12, fonts);
		fz_place_story(ctx, story, where, &filled);
		used = fz_is_empty_rect(filled) ? 0 : filled.y1 - where.y0;
		if (dev) fz_draw_story(ctx, story, dev, fz_identity);
	}
	fz_always(ctx)
	{
		fz_drop_story(ctx, story);
		fz_drop_buffer(ctx, buf);
	}
	fz_catch(ctx)
		fz_rethrow(ctx);
	return used;
}

/* The height in points text takes when laid out `width` points wide (see salpdf_put_object). */
SAL_API int salpdf_measure_story(sal_doc *d, const char *html, const char *css, fz_archive *fonts, float width,
	float *height)
{
	int result = SAL_OK;
	fz_try(d->ctx)
		*height = lay_out_story(d->ctx, html, css, fonts, fz_make_rect(0, 0, width, 1e5f), NULL);
	fz_catch(d->ctx)
		result = sal_fail(d);
	return result;
}

/* Text laid out in `where` of a w x h box, as a form XObject of `doc`. It is drawn in a document of its own whose fonts
   are then cut down to the glyphs the text uses, and copied over from there: a font is never embedded whole. */
static pdf_obj *text_form(fz_context *ctx, pdf_document *doc, const char *html, const char *css, fz_archive *fonts,
	float w, float h, fz_rect where)
{
	pdf_document *tmp = NULL;
	fz_device *dev = NULL;
	pdf_obj *res = NULL, *page_obj = NULL, *copy = NULL, *form = NULL;
	fz_buffer *body = NULL;
	fz_rect box = fz_make_rect(0, 0, w, h);
	fz_var(tmp); fz_var(dev); fz_var(res); fz_var(page_obj); fz_var(copy); fz_var(body); fz_var(form);
	fz_try(ctx)
	{
		int first = 0;
		tmp = pdf_create_document(ctx);
		dev = pdf_page_write(ctx, tmp, box, &res, &body);
		lay_out_story(ctx, html, css, fonts, where, dev);
		fz_close_device(ctx, dev);
		page_obj = pdf_add_page(ctx, tmp, box, 0, res, body);
		pdf_insert_page(ctx, tmp, -1, page_obj);
		pdf_subset_fonts(ctx, tmp, 1, &first);
		copy = pdf_graft_object(ctx, doc, pdf_dict_get(ctx, pdf_lookup_page_obj(ctx, tmp, 0), PDF_NAME(Resources)));
		form = pdf_new_xobject(ctx, doc, box, fz_identity, copy, body);
	}
	fz_always(ctx)
	{
		fz_drop_device(ctx, dev);
		fz_drop_buffer(ctx, body);
		pdf_drop_obj(ctx, res);
		pdf_drop_obj(ctx, page_obj);
		pdf_drop_obj(ctx, copy);
		pdf_drop_document(ctx, tmp);
	}
	fz_catch(ctx)
	{
		pdf_drop_obj(ctx, form);
		fz_rethrow(ctx);
	}
	return form;
}

static void put_color(fz_context *ctx, pdf_obj *obj, pdf_obj *key, const float *rgb)
{
	if (rgb[0] < 0)
		pdf_dict_del(ctx, obj, key);
	else
	{
		pdf_obj *array = pdf_dict_put_array(ctx, obj, key, 3);
		pdf_array_push_real(ctx, array, rgb[0]);
		pdf_array_push_real(ctx, array, rgb[1]);
		pdf_array_push_real(ctx, array, rgb[2]);
	}
}

/* Creates or replaces (same /NM `name`) an object on a page: an annotation of `subtype` (FreeText, Square, Circle,
   Polygon, Line, Stamp) over x0,y0-x1,y1 (points, page as displayed) that keeps `data`, the SalPDF description
   (JSON), and `contents` (its text, for other readers). For those readers it also gets `da` (FreeText), `colors`
   (line r,g,b, fill r,g,b (r < 0 = none), line width; may be NULL) and `points` (x,y pairs on the page as displayed:
   the corners of a Polygon, the two ends of a Line).
   Its appearance is the box (w x h, origin bottom-left, y up, upright as displayed) painted by `ops`, which can use:
   /Im0 Do (the image `image`, an encoded file (PNG, JPEG, ...), or else the image of the object `image_of` on this
   page), /GS0 gs (opacity `opacity`, when below 1) and /Text0 Do (`html` laid out in tx0,ty0-tx1,ty1 of the box
   (origin top-left, y down) with `css` and `fonts`). */
SAL_API int salpdf_put_object(sal_doc *d, int page_number, const char *subtype, float x0, float y0, float x1, float y1,
	const char *name, const char *data, const char *contents, const char *da, const float *colors,
	const float *points, int point_count, const char *ops, float opacity,
	const unsigned char *image, size_t image_length, const char *image_of,
	const char *html, const char *css, fz_archive *fonts, float tx0, float ty0, float tx1, float ty1)
{
	fz_context *ctx = d->ctx;
	pdf_page *page = NULL;
	pdf_annot *annot = NULL;
	pdf_obj *res = NULL, *image_ref = NULL, *text = NULL, *gs = NULL;
	fz_buffer *content = NULL, *buf = NULL;
	fz_image *img = NULL;
	int result = SAL_OK;
	if (!sal_require_pdf(d)) return SAL_NOT_PDF;
	if (!(x1 > x0) || !(y1 > y0) || !name || !*name || !data || !subtype)
	{
		sal_set_error(d, "empty object");
		return SAL_ERROR;
	}
	fz_var(page); fz_var(annot); fz_var(res); fz_var(image_ref); fz_var(text); fz_var(gs);
	fz_var(content); fz_var(buf); fz_var(img);
	fz_try(ctx)
	{
		pdf_document *doc = d->pdf;
		fz_rect mediabox;
		fz_matrix ctm, inv, upright;
		float w = x1 - x0, h = y1 - y0;
		pdf_annot *old;
		pdf_obj *obj;
		int i;
		page = pdf_load_page(ctx, doc, page_number);
		pdf_page_transform(ctx, page, &mediabox, &ctm);
		inv = fz_invert_matrix(ctm);
		/* The box, y up, onto the page as displayed (y down), then into PDF space; the annotation's rectangle places it. */
		upright = fz_concat(fz_make_matrix(1, 0, 0, -1, 0, 0), inv);
		upright.e = upright.f = 0;

		res = pdf_new_dict(ctx, doc, 3);
		old = find_object(ctx, page, image_of);
		if (image && image_length > 0)
		{
			buf = fz_new_buffer_from_copied_data(ctx, image, image_length);
			img = fz_new_image_from_buffer(ctx, buf);
			image_ref = pdf_add_image(ctx, doc, img);
		}
		else if (old)
			image_ref = pdf_keep_obj(ctx, pdf_dict_getp(ctx, pdf_annot_obj(ctx, old), "AP/N/Resources/XObject/Im0"));
		if (image_ref) pdf_dict_puts(ctx, sub_dict(ctx, res, PDF_NAME(XObject)), "Im0", image_ref);
		if (opacity < 1)
		{
			gs = pdf_new_dict(ctx, doc, 2);
			pdf_dict_put_real(ctx, gs, PDF_NAME(CA), opacity < 0 ? 0 : opacity);
			pdf_dict_put_real(ctx, gs, PDF_NAME(ca), opacity < 0 ? 0 : opacity);
			pdf_dict_puts(ctx, sub_dict(ctx, res, PDF_NAME(ExtGState)), "GS0", gs);
		}
		if (html && *html)
		{
			text = text_form(ctx, doc, html, css, fonts, w, h, fz_make_rect(tx0, ty0, tx1, ty1));
			pdf_dict_puts(ctx, sub_dict(ctx, res, PDF_NAME(XObject)), "Text0", text);
		}
		content = fz_new_buffer(ctx, 256);
		if (ops) fz_append_string(ctx, content, ops);

		/* The same annotation when it is still of this kind, which keeps its place among the others. */
		annot = find_object(ctx, page, name);
		if (annot && strcmp(pdf_to_name(ctx, pdf_dict_get(ctx, pdf_annot_obj(ctx, annot), PDF_NAME(Subtype))), subtype))
		{
			pdf_delete_annot(ctx, page, annot);
			annot = NULL;
		}
		if (annot)
			pdf_keep_annot(ctx, annot);
		else
			annot = pdf_create_annot_raw(ctx, page, pdf_annot_type_from_string(ctx, subtype));
		obj = pdf_annot_obj(ctx, annot);
		pdf_dict_put(ctx, obj, PDF_NAME(P), page->obj);
		pdf_dict_put_rect(ctx, obj, PDF_NAME(Rect), fz_transform_rect(fz_make_rect(x0, y0, x1, y1), inv));
		pdf_dict_put_text_string(ctx, obj, PDF_NAME(NM), name);
		pdf_dict_put_int(ctx, obj, PDF_NAME(F), 4); /* Print */
		pdf_dict_put_text_string(ctx, obj, PDF_NAME(Contents), contents ? contents : "");
		pdf_dict_puts_drop(ctx, obj, SAL_OBJECT_KEY, pdf_new_text_string(ctx, data));
		if (da)
			pdf_dict_put_string(ctx, obj, PDF_NAME(DA), da, strlen(da));
		else
			pdf_dict_del(ctx, obj, PDF_NAME(DA));
		if (colors)
		{
			pdf_obj *bs;
			put_color(ctx, obj, PDF_NAME(C), colors);
			put_color(ctx, obj, PDF_NAME(IC), colors + 3);
			bs = pdf_dict_put_dict(ctx, obj, PDF_NAME(BS), 1);
			pdf_dict_put_real(ctx, bs, PDF_NAME(W), colors[6]);
		}
		pdf_dict_del(ctx, obj, PDF_NAME(Vertices));
		pdf_dict_del(ctx, obj, PDF_NAME(L));
		if (points && point_count > 0)
		{
			pdf_obj *array = pdf_dict_put_array(ctx, obj, !strcmp(subtype, "Line") ? PDF_NAME(L) : PDF_NAME(Vertices),
				point_count * 2);
			for (i = 0; i < point_count; i++)
			{
				fz_point p = fz_transform_point(fz_make_point(points[2 * i], points[2 * i + 1]), inv);
				pdf_array_push_real(ctx, array, p.x);
				pdf_array_push_real(ctx, array, p.y);
			}
		}
		pdf_set_annot_appearance(ctx, annot, "N", NULL, upright, fz_make_rect(0, 0, w, h), res, content);
		/* MuPDF would otherwise draw a look of its own for the annotation over this one. */
		pdf_set_annot_resynthesised(ctx, annot);
		pdf_clean_obj(ctx, obj);
	}
	fz_always(ctx)
	{
		fz_drop_buffer(ctx, content);
		fz_drop_buffer(ctx, buf);
		fz_drop_image(ctx, img);
		pdf_drop_obj(ctx, gs);
		pdf_drop_obj(ctx, text);
		pdf_drop_obj(ctx, image_ref);
		pdf_drop_obj(ctx, res);
		pdf_drop_annot(ctx, annot);
		fz_drop_page(ctx, (fz_page *)page);
	}
	fz_catch(ctx)
		result = sal_fail(d);
	return result;
}

/* The objects of a page, bottom to top: name length, name (UTF-8), rect (4 floats: x0, y0, x1, y1, page as
   displayed), data length, data (UTF-8 JSON); strings padded to 4 bytes, little-endian. Free with salpdf_buffer_drop. */
SAL_API fz_buffer *salpdf_page_objects(sal_doc *d, int page_number, unsigned char **data, size_t *length)
{
	fz_context *ctx = d->ctx;
	pdf_page *page = NULL;
	fz_buffer *buf = NULL;
	fz_var(page);
	fz_var(buf);
	if (!sal_require_pdf(d)) return NULL;
	fz_try(ctx)
	{
		pdf_annot *annot;
		page = pdf_load_page(ctx, d->pdf, page_number);
		buf = fz_new_buffer(ctx, 1024);
		for (annot = pdf_first_annot(ctx, page); annot; annot = pdf_next_annot(ctx, annot))
		{
			pdf_obj *obj = pdf_annot_obj(ctx, annot);
			const char *strings[2];
			fz_rect r;
			int k;
			if (!is_object(ctx, obj)) continue;
			strings[0] = pdf_dict_get_text_string(ctx, obj, PDF_NAME(NM));
			strings[1] = pdf_to_text_string(ctx, pdf_dict_gets(ctx, obj, SAL_OBJECT_KEY));
			r = pdf_bound_annot(ctx, annot);
			for (k = 0; k < 2; k++)
			{
				int n = (int)strlen(strings[k]);
				fz_append_int32_le(ctx, buf, n);
				fz_append_data(ctx, buf, strings[k], (size_t)n);
				while (n++ % 4) fz_append_byte(ctx, buf, 0);
				if (k == 0)
				{
					fz_append_data(ctx, buf, &r.x0, sizeof r.x0);
					fz_append_data(ctx, buf, &r.y0, sizeof r.y0);
					fz_append_data(ctx, buf, &r.x1, sizeof r.x1);
					fz_append_data(ctx, buf, &r.y1, sizeof r.y1);
				}
			}
		}
		*length = fz_buffer_storage(ctx, buf, data);
	}
	fz_always(ctx)
		fz_drop_page(ctx, (fz_page *)page);
	fz_catch(ctx)
	{
		fz_drop_buffer(ctx, buf);
		sal_set_error(d, fz_caught_message(ctx));
		return NULL;
	}
	return buf;
}

/* Keeps the objects named in `names` (separated by newlines) on a page, in that order, bottom to top, above the
   page's other annotations; its other objects are removed. */
SAL_API int salpdf_arrange_objects(sal_doc *d, int page_number, const char *names)
{
	fz_context *ctx = d->ctx;
	pdf_obj *list = NULL;
	int result = SAL_OK;
	if (!sal_require_pdf(d)) return SAL_NOT_PDF;
	fz_var(list);
	fz_try(ctx)
	{
		pdf_obj *page_obj = pdf_lookup_page_obj(ctx, d->pdf, page_number);
		pdf_obj *annots = pdf_dict_get(ctx, page_obj, PDF_NAME(Annots));
		int i, n = pdf_array_len(ctx, annots);
		const char *start = names ? names : "";
		list = pdf_new_array(ctx, d->pdf, n);
		for (i = 0; i < n; i++)
			if (!is_object(ctx, pdf_array_get(ctx, annots, i)))
				pdf_array_push(ctx, list, pdf_array_get(ctx, annots, i));
		while (*start)
		{
			const char *end = strchr(start, '\n');
			size_t len = end ? (size_t)(end - start) : strlen(start);
			for (i = 0; i < n; i++)
			{
				pdf_obj *annot = pdf_array_get(ctx, annots, i);
				const char *nm;
				if (!is_object(ctx, annot)) continue;
				nm = pdf_dict_get_text_string(ctx, annot, PDF_NAME(NM));
				if (strlen(nm) == len && !memcmp(nm, start, len))
				{
					pdf_array_push(ctx, list, annot);
					break;
				}
			}
			start += len;
			if (*start == '\n') start++;
		}
		if (pdf_array_len(ctx, list) > 0)
			pdf_dict_put(ctx, page_obj, PDF_NAME(Annots), list);
		else
			pdf_dict_del(ctx, page_obj, PDF_NAME(Annots));
	}
	fz_always(ctx)
		pdf_drop_obj(ctx, list);
	fz_catch(ctx)
		result = sal_fail(d);
	return result;
}

/* The image of an image object as a file: a JPEG as it is stored, any other as PNG (with its transparency). Free with
   salpdf_buffer_drop. */
SAL_API fz_buffer *salpdf_object_image(sal_doc *d, int page_number, const char *name, unsigned char **data,
	size_t *length)
{
	fz_context *ctx = d->ctx;
	pdf_page *page = NULL;
	fz_image *img = NULL;
	fz_buffer *buf = NULL;
	fz_var(page); fz_var(img); fz_var(buf);
	if (!sal_require_pdf(d)) return NULL;
	fz_try(ctx)
	{
		pdf_annot *annot;
		pdf_obj *xobj;
		fz_compressed_buffer *stored;
		page = pdf_load_page(ctx, d->pdf, page_number);
		annot = find_object(ctx, page, name);
		xobj = annot ? pdf_dict_getp(ctx, pdf_annot_obj(ctx, annot), "AP/N/Resources/XObject/Im0") : NULL;
		if (!xobj) fz_throw(ctx, FZ_ERROR_ARGUMENT, "no image object of that name on the page");
		img = pdf_load_image(ctx, d->pdf, xobj);
		stored = fz_compressed_image_buffer(ctx, img);
		if (stored && stored->params.type == FZ_IMAGE_JPEG && !img->mask)
			buf = fz_keep_buffer(ctx, stored->buffer);
		else
			buf = fz_new_buffer_from_image_as_png(ctx, img, fz_default_color_params);
		*length = fz_buffer_storage(ctx, buf, data);
	}
	fz_always(ctx)
	{
		fz_drop_image(ctx, img);
		fz_drop_page(ctx, (fz_page *)page);
	}
	fz_catch(ctx)
	{
		fz_drop_buffer(ctx, buf);
		sal_set_error(d, fz_caught_message(ctx));
		return NULL;
	}
	return buf;
}

/* Decodes an image file (PNG, JPEG, GIF, BMP, TIFF, ...) to BGRA pixels, alpha not premultiplied, `width` x `height`,
   tightly packed. Free with salpdf_buffer_drop. */
SAL_API fz_buffer *salpdf_decode_image(sal_doc *d, const unsigned char *file, size_t file_length, int *width,
	int *height, unsigned char **data, size_t *length)
{
	fz_context *ctx = d->ctx;
	fz_buffer *in = NULL, *out = NULL;
	fz_image *img = NULL;
	fz_pixmap *pix = NULL, *bgr = NULL;
	fz_var(in); fz_var(out); fz_var(img); fz_var(pix); fz_var(bgr);
	fz_try(ctx)
	{
		int x, y, w, h, n;
		unsigned char *dst;
		in = fz_new_buffer_from_copied_data(ctx, file, file_length);
		img = fz_new_image_from_buffer(ctx, in);
		pix = fz_get_pixmap_from_image(ctx, img, NULL, NULL, NULL, NULL);
		bgr = fz_convert_pixmap(ctx, pix, fz_device_bgr(ctx), NULL, NULL, fz_default_color_params, 1);
		w = bgr->w;
		h = bgr->h;
		n = bgr->n;
		out = fz_new_buffer(ctx, (size_t)w * h * 4);
		dst = out->data;
		for (y = 0; y < h; y++)
		{
			const unsigned char *src = bgr->samples + (size_t)y * bgr->stride;
			for (x = 0; x < w; x++, src += n, dst += 4)
			{
				int a = bgr->alpha ? src[3] : 255;
				if (a == 0)
					dst[0] = dst[1] = dst[2] = 0;
				else if (a == 255)
				{
					dst[0] = src[0]; dst[1] = src[1]; dst[2] = src[2];
				}
				else
				{
					dst[0] = (unsigned char)fz_mini(255, (src[0] * 255 + a / 2) / a);
					dst[1] = (unsigned char)fz_mini(255, (src[1] * 255 + a / 2) / a);
					dst[2] = (unsigned char)fz_mini(255, (src[2] * 255 + a / 2) / a);
				}
				dst[3] = (unsigned char)a;
			}
		}
		out->len = (size_t)w * h * 4;
		*width = w;
		*height = h;
		*length = fz_buffer_storage(ctx, out, data);
	}
	fz_always(ctx)
	{
		fz_drop_pixmap(ctx, bgr);
		fz_drop_pixmap(ctx, pix);
		fz_drop_image(ctx, img);
		fz_drop_buffer(ctx, in);
	}
	fz_catch(ctx)
	{
		fz_drop_buffer(ctx, out);
		sal_set_error(d, fz_caught_message(ctx));
		return NULL;
	}
	return out;
}

/* Encodes opaque BGRA pixels (`width` x `height`, rows `stride` bytes apart) as a JPEG file of `quality` 1-100.
   Free with salpdf_buffer_drop. */
SAL_API fz_buffer *salpdf_encode_jpeg(sal_doc *d, const unsigned char *pixels, int width, int height, int stride,
	int quality, unsigned char **data, size_t *length)
{
	fz_context *ctx = d->ctx;
	fz_buffer *out = NULL;
	fz_pixmap *pix = NULL;
	fz_var(out); fz_var(pix);
	fz_try(ctx)
	{
		int x, y;
		if (width < 1 || height < 1 || stride < width * 4 || quality < 1 || quality > 100)
			fz_throw(ctx, FZ_ERROR_ARGUMENT, "invalid image");
		pix = fz_new_pixmap(ctx, fz_device_rgb(ctx), width, height, NULL, 0);
		for (y = 0; y < height; y++)
		{
			const unsigned char *src = pixels + (size_t)y * stride;
			unsigned char *dst = pix->samples + (size_t)y * pix->stride;
			for (x = 0; x < width; x++, src += 4, dst += 3)
			{
				dst[0] = src[2]; dst[1] = src[1]; dst[2] = src[0];
			}
		}
		out = fz_new_buffer_from_pixmap_as_jpeg(ctx, pix, fz_default_color_params, quality, 0);
		*length = fz_buffer_storage(ctx, out, data);
	}
	fz_always(ctx)
		fz_drop_pixmap(ctx, pix);
	fz_catch(ctx)
	{
		fz_drop_buffer(ctx, out);
		sal_set_error(d, fz_caught_message(ctx));
		return NULL;
	}
	return out;
}

/* ------------------------------------------------------------------------------------------------------------------ */
/* save                                                                                                               */

/* Image rewriter settings for one kind of image (colour or grey; lossy = JPEG-like source, lossless = Flate-like). */
static void sal_image_kind(int *subsample_method, int *threshold, int *to, int *method, char **quality,
	int dpi, int recompress, char *quality_text)
{
	*subsample_method = FZ_SUBSAMPLE_BICUBIC;
	/* Like other PDF tools: only images above 1.5 x the target resolution are downsampled. */
	*threshold = dpi > 0 ? dpi + dpi / 2 : 0;
	*to = dpi;
	*method = recompress;
	*quality = quality_text;
}

/*
 * Makes the document smaller in memory; salpdf_save writes it.
 *   image_dpi        0 = keep the resolution, else images above 1.5 x image_dpi are downsampled to image_dpi
 *   jpeg_quality     0 = keep the encoding of JPEG images, else 1-100: JPEG images are re-encoded at that quality
 *   lossless_to_jpeg 1 = Flate (lossless) colour and grey images are also stored as JPEG
 *   subset_fonts     1 = embedded fonts keep only the glyphs the pages use
 *   strip_metadata   1 = the document information, XMP metadata, page thumbnails and private application data go
 * An image is only replaced when the new one is smaller.
 */
SAL_API int salpdf_compress(sal_doc *d, int image_dpi, int jpeg_quality, int lossless_to_jpeg, int subset_fonts,
	int strip_metadata)
{
	int result = SAL_OK;
	char quality[16];
	if (!sal_require_pdf(d)) return SAL_NOT_PDF;
	if (image_dpi < 0 || jpeg_quality < 0 || jpeg_quality > 100)
	{
		sal_set_error(d, "invalid compression settings");
		return SAL_ERROR;
	}
	fz_snprintf(quality, sizeof quality, "%d", jpeg_quality > 0 ? jpeg_quality : 75);
	fz_try(d->ctx)
	{
		if (image_dpi > 0 || jpeg_quality > 0 || lossless_to_jpeg)
		{
			pdf_image_rewriter_options opts;
			int lossy = jpeg_quality > 0 ? FZ_RECOMPRESS_JPEG : image_dpi > 0 ? FZ_RECOMPRESS_SAME : FZ_RECOMPRESS_NEVER;
			int lossless = lossless_to_jpeg ? FZ_RECOMPRESS_JPEG : image_dpi > 0 ? FZ_RECOMPRESS_LOSSLESS : FZ_RECOMPRESS_NEVER;
			int bitonal_dpi = image_dpi > 0 ? (image_dpi * 2 > 300 ? image_dpi * 2 : 300) : 0;
			memset(&opts, 0, sizeof opts);
			sal_image_kind(&opts.color_lossy_image_subsample_method, &opts.color_lossy_image_subsample_threshold,
				&opts.color_lossy_image_subsample_to, &opts.color_lossy_image_recompress_method,
				&opts.color_lossy_image_recompress_quality, image_dpi, lossy, quality);
			sal_image_kind(&opts.color_lossless_image_subsample_method, &opts.color_lossless_image_subsample_threshold,
				&opts.color_lossless_image_subsample_to, &opts.color_lossless_image_recompress_method,
				&opts.color_lossless_image_recompress_quality, image_dpi, lossless, quality);
			sal_image_kind(&opts.gray_lossy_image_subsample_method, &opts.gray_lossy_image_subsample_threshold,
				&opts.gray_lossy_image_subsample_to, &opts.gray_lossy_image_recompress_method,
				&opts.gray_lossy_image_recompress_quality, image_dpi, lossy, quality);
			sal_image_kind(&opts.gray_lossless_image_subsample_method, &opts.gray_lossless_image_subsample_threshold,
				&opts.gray_lossless_image_subsample_to, &opts.gray_lossless_image_recompress_method,
				&opts.gray_lossless_image_recompress_quality, image_dpi, lossless, quality);
			/* Black-and-white scans stay sharp: at least 300 dpi (twice the target), stored as CCITT fax. */
			sal_image_kind(&opts.bitonal_image_subsample_method, &opts.bitonal_image_subsample_threshold,
				&opts.bitonal_image_subsample_to, &opts.bitonal_image_recompress_method,
				&opts.bitonal_image_recompress_quality, bitonal_dpi,
				bitonal_dpi > 0 ? FZ_RECOMPRESS_FAX : FZ_RECOMPRESS_NEVER, quality);
			opts.recompress_when = FZ_RECOMPRESS_WHEN_SMALLER;
			pdf_rewrite_images(d->ctx, d->pdf, &opts);
		}
		if (subset_fonts)
			pdf_subset_fonts(d->ctx, d->pdf, 0, NULL);
		if (strip_metadata)
		{
			int i, count = pdf_count_pages(d->ctx, d->pdf);
			pdf_obj *trailer = pdf_trailer(d->ctx, d->pdf);
			pdf_obj *root = pdf_dict_get(d->ctx, trailer, PDF_NAME(Root));
			pdf_dict_del(d->ctx, trailer, PDF_NAME(Info));
			pdf_dict_del(d->ctx, root, PDF_NAME(Metadata));
			pdf_dict_del(d->ctx, root, PDF_NAME(PieceInfo));
			for (i = 0; i < count; i++)
			{
				pdf_obj *page = pdf_lookup_page_obj(d->ctx, d->pdf, i);
				pdf_dict_del(d->ctx, page, PDF_NAME(Thumb));
				pdf_dict_del(d->ctx, page, PDF_NAME(PieceInfo));
				pdf_dict_del(d->ctx, page, PDF_NAME(Metadata));
			}
		}
	}
	fz_catch(d->ctx)
		result = sal_fail(d);
	return result;
}

/* encrypt: 0 = keep/none, 1 = AES-256 with the given passwords and PDF /P permissions value. */
SAL_API int salpdf_save(sal_doc *d, const char *path_utf8, int compress, int garbage, int encrypt, int permissions,
	const char *user_password, const char *owner_password)
{
	int result = SAL_OK;
	if (!sal_require_pdf(d)) return SAL_NOT_PDF;
	fz_try(d->ctx)
	{
		pdf_write_options options = pdf_default_write_options;
		options.do_compress = compress;
		options.do_compress_images = compress;
		options.do_compress_fonts = compress;
		options.do_use_objstms = compress;
		options.do_garbage = garbage;
		if (encrypt)
		{
			options.do_encrypt = PDF_ENCRYPT_AES_256;
			options.permissions = permissions;
			fz_strlcpy(options.upwd_utf8, user_password ? user_password : "", sizeof options.upwd_utf8);
			fz_strlcpy(options.opwd_utf8, owner_password ? owner_password : "", sizeof options.opwd_utf8);
		}
		pdf_save_document(d->ctx, d->pdf, path_utf8, &options);
	}
	fz_catch(d->ctx)
		result = sal_fail(d);
	return result;
}
