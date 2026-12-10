//! Search commands: run a full-text query and enumerate folders for filtering.

use crate::commands::AppState;
use crate::core::searcher::{self, FolderItem, SearchResult, SortMode};
use tauri::State;

/// Run a search across file name/path/content.
///
/// `batch_id` restricts the search to one import batch, `folder` to documents
/// inside that directory, `sort` picks the result order (relevance by default),
/// and `exact` matches the whole input as one literal phrase.
#[tauri::command]
pub async fn search_files(
    state: State<'_, AppState>,
    query: String,
    limit: Option<usize>,
    batch_id: Option<String>,
    sort: Option<String>,
    folder: Option<String>,
    exact: Option<bool>,
) -> Result<Vec<SearchResult>, String> {
    let index = state.index();
    let limit = limit.unwrap_or(200);
    let sort = SortMode::parse(sort.as_deref());
    let exact = exact.unwrap_or(false);
    let handle =
        tauri::async_runtime::spawn_blocking(move || -> Result<Vec<SearchResult>, String> {
            searcher::search(
                &index,
                &query,
                limit,
                batch_id.as_deref(),
                sort,
                folder.as_deref(),
                exact,
            )
            .map_err(|e| e.to_string())
        });
    handle.await.map_err(|e| e.to_string())?
}

/// List the folders (parent directories) of indexed documents, so the UI can
/// offer a precise folder filter. Restricted to `batch_id` when provided.
#[tauri::command]
pub async fn list_folders(
    state: State<'_, AppState>,
    batch_id: Option<String>,
) -> Result<Vec<FolderItem>, String> {
    let index = state.index();
    let handle =
        tauri::async_runtime::spawn_blocking(move || -> Result<Vec<FolderItem>, String> {
            searcher::list_folders(&index, batch_id.as_deref()).map_err(|e| e.to_string())
        });
    handle.await.map_err(|e| e.to_string())?
}
