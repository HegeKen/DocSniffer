# DocSniffer 统一构建入口（现代版 + legacy/）
.PHONY: dev build check legacy-build legacy-test

# 现代版：开发模式
dev:
	pnpm dev

# 现代版：前端 + Tauri 打包（会先执行 npm run build）
build:
	pnpm tauri build

# 现代版：前端类型检查/构建 + Rust 编译检查
check:
	pnpm build
	cd src-tauri && cargo check

# Legacy：构建 net40 解决方案，并生成单文件 exe
legacy-build:
	dotnet build legacy/DocSnifferLegacy.sln -c Release

# Legacy：构建后运行 .NET 8 验证壳（跨平台可用）
legacy-test: legacy-build
	dotnet run --project legacy/tests/DocSnifferLegacy.Tests.Net8/DocSnifferLegacy.Tests.Net8.csproj -c Release
