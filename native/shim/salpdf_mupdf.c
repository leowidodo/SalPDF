// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later
//
// SPIKE-001 experiment: a thin C layer over the MuPDF C API (AGPL-3.0).
// Every document owns an independent fz_context created WITHOUT locks and WITHOUT cloning, so documents on
// different threads share no MuPDF state at all (no FZ_LOCK_ALLOC / FZ_LOCK_GLYPHCACHE contention).
// Rule: a document (and therefore its context) is used by one thread at a time; the managed side locks per document.
//
// Text is returned as one flat little-endian record stream per page instead of ~20 P/Invoke calls per character:
//   font  : int32 4, int32 index, int32 style, int32 nameLength, utf8 name bytes   (emitted before first use)
//   block : int32 1, float x0, y0, x1, y1
//   line  : int32 2, float x0, y0, x1, y1
//   char  : int32 3, int32 codepoint, float x0, y0, x1, y1, float size, uint32 argb, int32 fontIndex, int32 flags

#include <mupdf/fitz.h>
#include <string.h>

#if defined(_WIN32)
#define SAL_API __declspec(dllexport)
#else
#define SAL_API __attribute__((visibility("default")))
#endif

#define SAL_STORE_SIZE (64u << 20)

enum { SAL_OK = 0, SAL_ERROR = 1, SAL_PASSWORD = 2 };
enum { SAL_STYLE_BOLD = 1, SAL_STYLE_ITALIC = 2, SAL_STYLE_MONO = 4, SAL_STYLE_SERIF = 8 };

typedef struct sal_doc
{
	fz_context *ctx;
	fz_document *doc;
	char error[512];
} sal_doc;

static void sal_set_error(sal_doc *d, const char *message)
{
	fz_strlcpy(d->error, message ? message : "unknown error", sizeof d->error);
}

SAL_API const char *salpdf_version(void)
{
	return FZ_VERSION;
}

SAL_API const char *salpdf_last_error(sal_doc *d)
{
	return d ? d->error : "";
}

SAL_API sal_doc *salpdf_open(const char *path_utf8, const char *password, int *status, char *error, int error_length)
{
	fz_context *ctx = fz_new_context(NULL, NULL, SAL_STORE_SIZE);
	sal_doc *d = NULL;
	int result = SAL_OK;
	if (!ctx)
	{
		*status = SAL_ERROR;
		if (error && error_length > 0) fz_strlcpy(error, "cannot create MuPDF context", error_length);
		return NULL;
	}
	fz_try(ctx)
	{
		fz_register_document_handlers(ctx);
		d = fz_malloc_struct(ctx, sal_doc);
		d->ctx = ctx;
		d->doc = fz_open_document(ctx, path_utf8);
		if (fz_needs_password(ctx, d->doc) && (!password || !fz_authenticate_password(ctx, d->doc, password)))
			result = SAL_PASSWORD;
	}
	fz_catch(ctx)
	{
		result = SAL_ERROR;
		if (error && error_length > 0) fz_strlcpy(error, fz_caught_message(ctx), error_length);
	}
	*status = result;
	if (result != SAL_OK)
	{
		if (d)
		{
			fz_drop_document(ctx, d->doc);
			fz_free(ctx, d);
		}
		fz_drop_context(ctx);
		return NULL;
	}
	return d;
}

SAL_API void salpdf_close(sal_doc *d)
{
	fz_context *ctx;
	if (!d) return;
	ctx = d->ctx;
	fz_drop_document(ctx, d->doc);
	fz_free(ctx, d);
	fz_drop_context(ctx);
}

SAL_API int salpdf_page_count(sal_doc *d)
{
	int count = -1;
	fz_try(d->ctx)
		count = fz_count_pages(d->ctx, d->doc);
	fz_catch(d->ctx)
		sal_set_error(d, fz_caught_message(d->ctx));
	return count;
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
	{
		sal_set_error(d, fz_caught_message(ctx));
		result = SAL_ERROR;
	}
	return result;
}

/* Renders a page (with annotations) to a BGR pixmap on white, exactly like fz_new_pixmap_from_page (no alpha).
   Returns the pixmap (*components = 3); free with salpdf_pixmap_drop. */
SAL_API fz_pixmap *salpdf_render(sal_doc *d, int page_number, float dpi,
	int *width, int *height, int *stride, int *components, unsigned char **samples)
{
	fz_context *ctx = d->ctx;
	fz_page *page = NULL;
	fz_device *dev = NULL;
	fz_pixmap *pix = NULL;
	fz_var(page);
	fz_var(dev);
	fz_var(pix);
	fz_try(ctx)
	{
		fz_matrix ctm = fz_scale(dpi / 72.0f, dpi / 72.0f);
		fz_irect bbox;
		page = fz_load_page(ctx, d->doc, page_number);
		bbox = fz_round_rect(fz_transform_rect(fz_bound_page(ctx, page), ctm));
		pix = fz_new_pixmap_with_bbox(ctx, fz_device_bgr(ctx), bbox, NULL, 0);
		fz_clear_pixmap_with_value(ctx, pix, 255);
		dev = fz_new_draw_device(ctx, ctm, pix);
		fz_run_page(ctx, page, dev, fz_identity, NULL);
		fz_close_device(ctx, dev);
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

static void put_rect(fz_context *ctx, fz_buffer *buf, int tag, fz_rect r)
{
	float v[4] = { r.x0, r.y0, r.x1, r.y1 };
	fz_append_int32_le(ctx, buf, tag);
	fz_append_data(ctx, buf, v, sizeof v);
}

#define SAL_MAX_FONTS 256

/* Structured text of one page as a record stream (see header). Free with salpdf_buffer_drop. */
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
		fz_stext_block *block;
		fz_rect bounds;
		options.flags = flags;
		page = fz_load_page(ctx, d->doc, page_number);
		bounds = fz_bound_page(ctx, page);
		*page_width = bounds.x1 - bounds.x0;
		*page_height = bounds.y1 - bounds.y0;
		text = fz_new_stext_page_from_page(ctx, page, &options);
		buf = fz_new_buffer(ctx, 64 * 1024);
		for (block = text->first_block; block; block = block->next)
		{
			fz_stext_line *line;
			if (block->type != FZ_STEXT_BLOCK_TEXT) continue;
			put_rect(ctx, buf, 1, block->bbox);
			for (line = block->u.t.first_line; line; line = line->next)
			{
				fz_stext_char *ch;
				put_rect(ctx, buf, 2, line->bbox);
				for (ch = line->first_char; ch; ch = ch->next)
				{
					int font_index = -1, i;
					fz_rect r = fz_rect_from_quad(ch->quad);
					float v[5] = { r.x0, r.y0, r.x1, r.y1, ch->size };
					for (i = 0; i < font_count; i++)
						if (fonts[i] == ch->font) { font_index = i; break; }
					if (font_index < 0 && font_count < SAL_MAX_FONTS && ch->font)
					{
						const char *name = fz_font_name(ctx, ch->font);
						int style = 0;
						size_t n = name ? strlen(name) : 0;
						if (fz_font_is_bold(ctx, ch->font)) style |= SAL_STYLE_BOLD;
						if (fz_font_is_italic(ctx, ch->font)) style |= SAL_STYLE_ITALIC;
						if (fz_font_is_monospaced(ctx, ch->font)) style |= SAL_STYLE_MONO;
						if (fz_font_is_serif(ctx, ch->font)) style |= SAL_STYLE_SERIF;
						font_index = font_count;
						fonts[font_count++] = ch->font;
						fz_append_int32_le(ctx, buf, 4);
						fz_append_int32_le(ctx, buf, font_index);
						fz_append_int32_le(ctx, buf, style);
						fz_append_int32_le(ctx, buf, (int)n);
						if (n) fz_append_data(ctx, buf, name, n);
					}
					fz_append_int32_le(ctx, buf, 3);
					fz_append_int32_le(ctx, buf, ch->c);
					fz_append_data(ctx, buf, v, sizeof v);
					fz_append_int32_le(ctx, buf, (int)ch->argb);
					fz_append_int32_le(ctx, buf, font_index);
					fz_append_int32_le(ctx, buf, ch->flags);
				}
			}
		}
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

/* Bold flag of a stext char as defined by this MuPDF build (so the managed side need not hard-code it). */
SAL_API int salpdf_stext_bold_flag(void)
{
	return FZ_STEXT_BOLD;
}
