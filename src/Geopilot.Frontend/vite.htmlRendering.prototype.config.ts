// PROTOTYPE (HtmlRendering): builds htmlRendering.prototype.html into one self-contained file that a visualization
// process fills with its envelope. Script, styles and fonts are inlined, since a file opened from disk can load none.
import { createHash } from "node:crypto";
import { fileURLToPath, URL } from "node:url";
import react from "@vitejs/plugin-react";
import { defineConfig, Plugin } from "vite";

const escapeRegExp = (text: string) => text.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");

// Inside an inline script "</script" would end the element; escaped, it means the same in JavaScript.
const escapeInlineScript = (code: string) => code.replace(/<\/(script)/gi, "<\\/$1");

const sha256 = (text: string) => `'sha256-${createHash("sha256").update(text, "utf8").digest("base64")}'`;

const inlineIntoHtml = (): Plugin => ({
  name: "html-rendering-inline",
  enforce: "post",
  generateBundle(_, bundle) {
    const htmlFile = Object.values(bundle).find(file => file.fileName.endsWith(".html"));
    if (htmlFile?.type !== "asset") throw new Error("The HTML template is missing from the bundle.");

    let html = String(htmlFile.source);
    const scriptHashes: string[] = [];
    for (const file of Object.values(bundle)) {
      if (file === htmlFile) continue;
      const reference = escapeRegExp(file.fileName);
      if (file.type === "chunk") {
        const code = escapeInlineScript(file.code);
        // "<!--" followed by "<script" would keep the parser from ending the element where the code ends.
        if (code.includes("<!--")) throw new Error(`${file.fileName} contains "<!--" and cannot be inlined as it is.`);
        scriptHashes.push(sha256(code));
        html = html.replace(
          new RegExp(`<script[^>]*src="[^"]*${reference}"[^>]*></script>`),
          () => `<script type="module">${code}</script>`,
        );
      } else if (file.fileName.endsWith(".css")) {
        html = html.replace(
          new RegExp(`<link[^>]*href="[^"]*${reference}"[^>]*>`),
          () => `<style>${file.source}</style>`,
        );
      } else {
        throw new Error(`${file.fileName} was not inlined; the file must not depend on anything beside it.`);
      }
      delete bundle[file.fileName];
    }

    // Only the inlined script may run. Data the file carries can therefore never execute, and the map may load its
    // base map from any https host, as each pipeline configures its own.
    const contentSecurityPolicy = [
      "default-src 'none'",
      `script-src ${scriptHashes.join(" ")}`,
      "style-src 'unsafe-inline'",
      "img-src data: blob: https:",
      "font-src data:",
      "connect-src https:",
      "base-uri 'none'",
      "form-action 'none'",
    ].join("; ");
    htmlFile.source = html.replace(
      '<meta charset="UTF-8" />',
      charset => `${charset}\n    <meta http-equiv="Content-Security-Policy" content="${contentSecurityPolicy}" />`,
    );
  },
});

// noinspection JSUnusedGlobalSymbols
export default defineConfig({
  plugins: [react(), inlineIntoHtml()],
  resolve: {
    tsconfigPaths: true,
    alias: {
      "@": fileURLToPath(new URL("./src", import.meta.url)),
    },
  },
  base: "./",
  publicDir: false,
  build: {
    outDir: "dist-html-rendering",
    emptyOutDir: true,
    assetsInlineLimit: () => true,
    cssCodeSplit: false,
    modulePreload: false,
    reportCompressedSize: false,
    rolldownOptions: {
      input: "htmlRendering.prototype.html",
      output: { codeSplitting: false },
    },
  },
});
