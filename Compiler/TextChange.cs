// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

namespace Monad.Compiler;

/// <summary>Replace a half-open UTF-16 span in the original snapshot. An empty span inserts,
/// and an empty replacement deletes. Edits may split CRLF or a surrogate pair.</summary>
public readonly record struct TextChange(TextSpan Span, string NewText);
