import { useEffect, useState } from "react";
import {
  BatchItem,
  FolderItem,
  listBatches,
  listFolders,
  SortMode,
} from "../lib/api";

export interface SearchParams {
  query: string;
  batchId: string;
  folder: string;
  sort: SortMode;
  exact: boolean;
}

interface Props {
  onSearch: (params: SearchParams) => void;
  busy: boolean;
  /** Bump to reload folder options (e.g. after a new scan). */
  refreshKey?: number;
}

const SORT_OPTIONS: [SortMode, string][] = [
  ["relevance", "相关性"],
  ["mtime_desc", "修改时间（新→旧）"],
  ["mtime_asc", "修改时间（旧→新）"],
  ["name_asc", "文件名（A→Z）"],
  ["name_desc", "文件名（Z→A）"],
  ["size_desc", "大小（大→小）"],
  ["size_asc", "大小（小→大）"],
];

export default function SearchBar({ onSearch, busy, refreshKey = 0 }: Props) {
  const [value, setValue] = useState("");
  const [batchId, setBatchId] = useState("");
  const [folder, setFolder] = useState("");
  const [sort, setSort] = useState<SortMode>("relevance");
  const [exact, setExact] = useState(false);
  const [batches, setBatches] = useState<BatchItem[]>([]);
  const [folders, setFolders] = useState<FolderItem[]>([]);

  useEffect(() => {
    listBatches()
      .then(setBatches)
      .catch(() => setBatches([]));
  }, []);

  // Folder filter only makes sense inside the selected batch, so switching
  // batches clears it.
  useEffect(() => {
    setFolder("");
  }, [batchId]);

  // Folder options follow the selected index (batch) and the index contents.
  useEffect(() => {
    let cancelled = false;
    listFolders(batchId || undefined)
      .then((list) => {
        if (!cancelled) setFolders(list);
      })
      .catch(() => {
        if (!cancelled) setFolders([]);
      });
    return () => {
      cancelled = true;
    };
  }, [batchId, refreshKey]);

  const submit = () => {
    if (value.trim()) onSearch({ query: value.trim(), batchId, folder, sort, exact });
  };

  const changeFolder = (next: string) => {
    setFolder(next);
    if (value.trim()) onSearch({ query: value.trim(), batchId, folder: next, sort, exact });
  };

  const changeSort = (next: SortMode) => {
    setSort(next);
    if (value.trim()) onSearch({ query: value.trim(), batchId, folder, sort: next, exact });
  };

  const changeExact = (next: boolean) => {
    setExact(next);
    if (value.trim()) onSearch({ query: value.trim(), batchId, folder, sort, exact: next });
  };

  return (
    <div className="search-panel">
      <div className="search-bar">
        <input
          className="search-input"
          placeholder='搜索文件名 / 内容，支持高级语法如 path:reports ext:pdf size:>10mb -draft'
          value={value}
          onChange={(e) => setValue(e.target.value)}
          onKeyDown={(e) => e.key === "Enter" && submit()}
        />
        <label
          className="exact-toggle"
          title="选中后整段输入作为完整短语匹配：不拆分关键词，也不解析 path:/size: 等高级语法"
        >
          <input
            type="checkbox"
            checked={exact}
            onChange={(e) => changeExact(e.target.checked)}
          />
          精确查找
        </label>
        <button className="btn primary" onClick={submit} disabled={busy}>
          {busy ? "搜索中…" : "搜索"}
        </button>
      </div>

      <div className="search-filters">
        <select
          className="filter-select"
          value={batchId}
          onChange={(e) => setBatchId(e.target.value)}
          title="搜索范围：指定索引（导入批次）"
        >
          <option value="">全部索引</option>
          {(batches ?? []).map((b) => (
            <option key={b.id} value={b.id}>
              {b.name}（{b.documents.toLocaleString()} 个文档）
            </option>
          ))}
        </select>

        <select
          className="filter-select"
          value={folder}
          onChange={(e) => changeFolder(e.target.value)}
          title="按文件夹精确搜索（含子目录）"
        >
          <option value="">全部文件夹</option>
          {folders.map((f) => (
            <option key={f.path} value={f.path}>
              {f.path}（{f.documents}）
            </option>
          ))}
        </select>

        <select
          className="filter-select sort-select"
          value={sort}
          onChange={(e) => changeSort(e.target.value as SortMode)}
          title="结果排序"
        >
          {SORT_OPTIONS.map(([key, label]) => (
            <option key={key} value={key}>
              {label}
            </option>
          ))}
        </select>
      </div>
    </div>
  );
}
