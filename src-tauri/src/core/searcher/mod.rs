//! Query engine.
//!
//! Preprocesses the advanced search syntax (size/mtime human units), runs the
//! query on the Tantivy index with BM25 relevance scoring, and assembles
//! `SearchResult`s including a content snippet (produced by re-reading the file
//! since `content` is intentionally not stored).

pub mod parser;

use crate::core::extractor::extract_text;
use crate::core::indexer::{Fields, IndexManager};
use serde::Serialize;
use std::collections::HashMap;
use std::path::Path;
use tantivy::collector::{DocSetCollector, TopDocs};
use tantivy::query::{AllQuery, BooleanQuery, Occur, Query, TermQuery};
use tantivy::schema::{IndexRecordOption, Value};
use tantivy::{Searcher, TantivyDocument, Term};

/// A single search hit returned to the front-end.
#[derive(Debug, Clone, Serialize)]
pub struct SearchResult {
    pub id: String,
    pub path: String,
    pub name: String,
    pub ext: String,
    pub size: u64,
    pub mtime: u64,
    pub score: f32,
    pub snippet: String,
}

/// A folder (parent directory) holding indexed files, for the folder filter.
#[derive(Debug, Clone, Serialize)]
pub struct FolderItem {
    pub path: String,
    pub name: String,
    pub documents: usize,
}

/// Maximum number of folders offered in the UI dropdown; a very large tree
/// would make the native select unusable.
const MAX_FOLDERS: usize = 500;

/// Result ordering selected in the UI.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum SortMode {
    Relevance,
    MtimeAsc,
    MtimeDesc,
    NameAsc,
    NameDesc,
    SizeAsc,
    SizeDesc,
}

impl SortMode {
    /// Parse the front-end sort key. Unknown/absent values mean BM25 relevance.
    pub fn parse(raw: Option<&str>) -> Self {
        match raw.unwrap_or("").trim().to_ascii_lowercase().as_str() {
            "mtime_asc" => SortMode::MtimeAsc,
            "mtime_desc" => SortMode::MtimeDesc,
            "name_asc" => SortMode::NameAsc,
            "name_desc" => SortMode::NameDesc,
            "size_asc" => SortMode::SizeAsc,
            "size_desc" => SortMode::SizeDesc,
            _ => SortMode::Relevance,
        }
    }
}

/// Run a search and return at most `limit` results.
///
/// When `batch_id` is given, the results are restricted to documents belonging
/// to that import batch. When `folder` is given, only documents located inside
/// that directory (or its sub-directories) are returned. When `exact` is set the
/// whole input is matched as one literal phrase instead of being split into
/// BM25 terms.
pub fn search(
    indexmgr: &IndexManager,
    raw_query: &str,
    limit: usize,
    batch_id: Option<&str>,
    sort: SortMode,
    folder: Option<&str>,
    exact: bool,
) -> tantivy::Result<Vec<SearchResult>> {
    // Exact mode compares the whole input as a phrase, so it is fed to the
    // query parser verbatim (advanced syntax and size/date filters included).
    let pre = if exact {
        if !has_searchable_chars(raw_query) {
            return Ok(Vec::new());
        }
        quote_phrase(raw_query.trim())
    } else {
        // Rewrite human-friendly size/date filters into Tantivy-syntax first.
        parser::preprocess(raw_query)
    };
    let parsed = indexmgr.parse_query(&pre)?;

    let query: Box<dyn Query> = match batch_id {
        Some(bid) if !bid.is_empty() => {
            let term = Term::from_field_text(indexmgr.fields.batch_id, bid);
            let batch_q: Box<dyn Query> = Box::new(TermQuery::new(term, IndexRecordOption::Basic));
            Box::new(BooleanQuery::new(vec![
                (Occur::Must, parsed),
                (Occur::Must, batch_q),
            ]))
        }
        _ => parsed,
    };

    let limit = limit.max(1);
    let folder = folder.map(str::trim).filter(|f| !f.is_empty());
    let reader = indexmgr.reader()?;
    let searcher = reader.searcher();
    let highlight = extract_highlight_terms(raw_query);

    // Fast path: BM25 order without a folder constraint lets Tantivy keep only
    // the top `limit` documents, so we never materialise the whole match set.
    if sort == SortMode::Relevance && folder.is_none() {
        let top_docs = searcher.search(&query, &TopDocs::with_limit(limit))?;
        let mut results = Vec::with_capacity(top_docs.len());
        for (score, doc_addr) in top_docs {
            let doc = match searcher.doc::<TantivyDocument>(doc_addr) {
                Ok(d) => d,
                Err(_) => continue,
            };
            results.push(doc_to_result(&indexmgr.fields, &doc, score, &highlight));
        }
        return Ok(results);
    }

    // Sorting by a metadata field (or filtering by folder) has to look at every
    // match: otherwise "newest first" would only reorder the current page.
    let mut candidates = collect_candidates(&indexmgr.fields, &searcher, &query, folder)?;
    sort_candidates(&mut candidates, sort);
    candidates.truncate(limit);

    Ok(candidates
        .into_iter()
        .map(|c| SearchResult {
            snippet: make_snippet(&c.path, &highlight),
            id: c.id,
            path: c.path,
            name: c.name,
            ext: c.ext,
            size: c.size,
            mtime: c.mtime,
            score: c.score,
        })
        .collect())
}

/// List the distinct parent directories of indexed documents, with the number
/// of documents in each. When `batch_id` is given only that batch is scanned.
pub fn list_folders(
    indexmgr: &IndexManager,
    batch_id: Option<&str>,
) -> tantivy::Result<Vec<FolderItem>> {
    let reader = indexmgr.reader()?;
    let searcher = reader.searcher();

    let query: Box<dyn Query> = match batch_id {
        Some(bid) if !bid.is_empty() => Box::new(TermQuery::new(
            Term::from_field_text(indexmgr.fields.batch_id, bid),
            IndexRecordOption::Basic,
        )),
        _ => Box::new(AllQuery),
    };

    let addrs = searcher.search(&query, &DocSetCollector)?;
    let mut counts: HashMap<String, usize> = HashMap::new();
    for addr in addrs {
        let Ok(doc) = searcher.doc::<TantivyDocument>(addr) else {
            continue;
        };
        let Some(path) = doc.get_first(indexmgr.fields.path).and_then(|v| v.as_str()) else {
            continue;
        };
        let Some(parent) = Path::new(path).parent() else {
            continue;
        };
        let parent = parent.to_string_lossy();
        if parent.is_empty() {
            continue;
        }
        *counts.entry(parent.into_owned()).or_insert(0) += 1;
    }

    let mut folders: Vec<FolderItem> = counts
        .into_iter()
        .map(|(path, documents)| FolderItem {
            name: Path::new(&path)
                .file_name()
                .map(|n| n.to_string_lossy().into_owned())
                .unwrap_or_else(|| path.clone()),
            path,
            documents,
        })
        .collect();
    folders.sort_by(|a, b| a.path.cmp(&b.path));
    folders.truncate(MAX_FOLDERS);
    Ok(folders)
}

/// A matched document reduced to the fields needed for filtering and sorting.
struct Candidate {
    id: String,
    path: String,
    name: String,
    /// Lower-cased name, precomputed so name sorting allocates per doc, not per
    /// comparison.
    name_key: String,
    ext: String,
    size: u64,
    mtime: u64,
    score: f32,
}

/// Collect every match of `query` (optionally restricted to `folder`).
fn collect_candidates(
    fields: &Fields,
    searcher: &Searcher,
    query: &dyn Query,
    folder: Option<&str>,
) -> tantivy::Result<Vec<Candidate>> {
    // `TopDocs` needs an explicit ceiling; the number of docs in the index is
    // the largest possible number of matches.
    let all_docs = searcher.num_docs().max(1) as usize;
    let top_docs = searcher.search(query, &TopDocs::with_limit(all_docs))?;

    let mut out = Vec::with_capacity(top_docs.len());
    for (score, addr) in top_docs {
        let Ok(doc) = searcher.doc::<TantivyDocument>(addr) else {
            continue;
        };
        let text = |f| {
            doc.get_first(f)
                .and_then(|v| v.as_str())
                .unwrap_or_default()
                .to_string()
        };
        let num = |f| doc.get_first(f).and_then(|v| v.as_u64()).unwrap_or(0);

        let path = text(fields.path);
        if let Some(folder) = folder {
            if !path_in_folder(&path, folder) {
                continue;
            }
        }
        let name = text(fields.name);
        out.push(Candidate {
            name_key: name.to_lowercase(),
            name,
            path,
            id: text(fields.id),
            ext: text(fields.ext),
            size: num(fields.size),
            mtime: num(fields.mtime),
            score,
        });
    }
    Ok(out)
}

/// Order candidates in place according to `sort` (stable, with name/path ties).
fn sort_candidates(list: &mut [Candidate], sort: SortMode) {
    use std::cmp::Ordering;
    match sort {
        SortMode::Relevance => list.sort_by(|a, b| {
            b.score
                .partial_cmp(&a.score)
                .unwrap_or(Ordering::Equal)
                .then_with(|| a.path.cmp(&b.path))
        }),
        SortMode::MtimeDesc => list.sort_by(|a, b| {
            b.mtime
                .cmp(&a.mtime)
                .then_with(|| a.name_key.cmp(&b.name_key))
        }),
        SortMode::MtimeAsc => list.sort_by(|a, b| {
            a.mtime
                .cmp(&b.mtime)
                .then_with(|| a.name_key.cmp(&b.name_key))
        }),
        SortMode::NameAsc => list.sort_by(|a, b| {
            a.name_key
                .cmp(&b.name_key)
                .then_with(|| a.path.cmp(&b.path))
        }),
        SortMode::NameDesc => list.sort_by(|a, b| {
            b.name_key
                .cmp(&a.name_key)
                .then_with(|| a.path.cmp(&b.path))
        }),
        SortMode::SizeDesc => list.sort_by(|a, b| {
            b.size
                .cmp(&a.size)
                .then_with(|| a.name_key.cmp(&b.name_key))
        }),
        SortMode::SizeAsc => list.sort_by(|a, b| {
            a.size
                .cmp(&b.size)
                .then_with(|| a.name_key.cmp(&b.name_key))
        }),
    }
}

/// Whether `s` contains anything the tokenizer could index (i.e. the phrase is
/// not made of punctuation only).
fn has_searchable_chars(s: &str) -> bool {
    s.chars()
        .any(|c| c.is_alphanumeric() || (c as u32) >= 0x2e80)
}

/// Wrap the raw input into a quoted phrase so the query parser matches it as a
/// contiguous sequence of tokens instead of independent BM25 terms.
fn quote_phrase(raw: &str) -> String {
    let mut out = String::with_capacity(raw.len() + 2);
    out.push('"');
    for ch in raw.chars() {
        if ch == '"' || ch == '\\' {
            out.push('\\');
        }
        out.push(ch);
    }
    out.push('"');
    out
}

/// Whether `path` lives directly in `folder` or below it.
///
/// Comparison is case-insensitive because macOS/Windows file systems are, and
/// both separators are accepted so a Windows folder never fails to match.
fn path_in_folder(path: &str, folder: &str) -> bool {
    let normalized = folder.trim_end_matches(['/', '\\']);
    if normalized.is_empty() {
        // File-system root: every absolute path lives below it.
        return path.starts_with('/') || path.starts_with('\\');
    }
    let p = path.to_lowercase();
    let f = normalized.to_lowercase();
    match p.strip_prefix(&f) {
        Some(rest) => rest.is_empty() || rest.starts_with('/') || rest.starts_with('\\'),
        None => false,
    }
}

/// Map a Tantivy document + score into a `SearchResult`.
fn doc_to_result(
    fields: &Fields,
    doc: &TantivyDocument,
    score: f32,
    highlight: &[String],
) -> SearchResult {
    let s = |f: tantivy::schema::Field| {
        doc.get_first(f)
            .and_then(|v| v.as_str())
            .map(|x| x.to_string())
            .unwrap_or_default()
    };
    let u = |f: tantivy::schema::Field| doc.get_first(f).and_then(|v| v.as_u64()).unwrap_or(0);

    let path = s(fields.path);
    let name = s(fields.name);
    let ext = s(fields.ext);
    let snippet = make_snippet(&path, highlight);

    SearchResult {
        id: s(fields.id),
        path,
        name,
        ext,
        size: u(fields.size),
        mtime: u(fields.mtime),
        score,
        snippet,
    }
}

/// Extract simple highlight terms from a raw query (ASCII runs + CJK unigrams),
/// so the snippet can underline whatever the user is searching for.
fn extract_highlight_terms(raw: &str) -> Vec<String> {
    let mut terms = Vec::new();
    let mut cur = String::new();
    for ch in raw.chars() {
        if ch.is_alphanumeric() || (ch as u32) >= 0x2e80 {
            cur.push(ch.to_lowercase().next().unwrap_or(ch));
        } else if !cur.is_empty() {
            terms.push(std::mem::take(&mut cur));
        }
    }
    if !cur.is_empty() {
        terms.push(cur);
    }
    terms
}

/// Snap a byte index down to the nearest UTF-8 char boundary (`i` inclusive).
fn floor_char_boundary(s: &str, mut i: usize) -> usize {
    while i > 0 && !s.is_char_boundary(i) {
        i -= 1;
    }
    i
}

/// Best-effort snippet: re-read the file's text (content is not stored), find
/// the first highlighted term and show a window around it.
fn make_snippet(path: &str, highlight: &[String]) -> String {
    if highlight.is_empty() {
        return String::new();
    }
    let mut text = match extract_text(Path::new(path)) {
        Some(t) => t,
        None => return String::new(),
    };
    // Collapse whitespace to keep the snippet compact.
    text = text.split_whitespace().collect::<Vec<_>>().join(" ");

    let lower = text.to_lowercase();
    let mut best: Option<(usize, usize)> = None; // (start, end) of first match
    for term in highlight {
        let t = term.to_lowercase();
        if let Some(pos) = lower.find(&t) {
            best = Some((pos, pos + t.len()));
            break;
        }
    }

    let Some((start, end)) = best else {
        // No term found in content; fall back to the file name.
        return std::path::Path::new(path)
            .file_name()
            .map(|n| n.to_string_lossy().into_owned())
            .unwrap_or_default();
    };

    let window = 160usize;
    let len = text.len();
    // Snap the window edges to UTF-8 char boundaries so we never slice in the
    // middle of a multi-byte character (e.g. CJK), which would panic.
    let from = floor_char_boundary(&text, start.saturating_sub(window / 2).min(len));
    let to = floor_char_boundary(&text, len.min(end + window / 2));
    let mut snip = text[from..to].to_string();
    if from > 0 {
        snip = format!("…{}", snip);
    }
    if to < len {
        snip.push('…');
    }
    snip
}
