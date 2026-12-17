---
name: files
version: 1.0.0
title: Files
description: Type definitions for filesystem structural and temporal analysis
authors: cop-team
tags: types, filesystem, analysis
---

# Files

Defines the type system for filesystem structural and temporal analysis. Import with `import files` in `.cop` files.

Provides types for: Folder, File.
Provides collections for: Folders, Files.

`files()` and `folders()` skip paths that Git ignores (`.gitignore`, `.git/info/exclude`, and the
global excludes file) when the target is inside a Git work tree, so build output such as `target/`
or `bin/` never appears. Language parsers such as `csharp.parse()` and `rust.parse()` apply the
same rule. Outside a Git work tree only the built-in directory exclusions apply.