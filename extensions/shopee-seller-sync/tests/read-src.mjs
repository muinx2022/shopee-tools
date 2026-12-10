// Đọc file nguồn cho test, CHUẨN HOÁ xuống dòng CRLF → LF. Repo bật core.autocrlf nên checkout ra CRLF; test dò chuỗi có \n (indexOf / lastIndexOf / split / regex) sẽ
// hỏng âm thầm nếu đọc nguyên văn. MỌI test đọc nguồn extension (.js / .html / .json) phải qua đây. (Không khớp "*.test.mjs" nên node --test không chạy nó như test.)
import fs from "node:fs";

export const readSrc = (p) => fs.readFileSync(p, "utf8").replace(/\r\n/g, "\n");
