import { fileURLToPath } from "node:url";
import js from "@eslint/js";
import { defineConfig, globalIgnores } from "eslint/config";
import globals from "globals";

const repositoryRoot = fileURLToPath(new URL("../../", import.meta.url));

export default defineConfig([
  globalIgnores([
    "**/node_modules/**",
    "**/bin/**",
    "**/obj/**",
    "**/artifacts/**",
    "**/*.min.js"
  ]),
  {
    ...js.configs.recommended,
    basePath: repositoryRoot,
    files: ["src/**/*.js", "tests/OpenKustoExplorer.BrowserSmoke/**/*.{js,mjs}"],
    languageOptions: {
      globals: globals.browser
    },
    rules: {
      ...js.configs.recommended.rules,
      "no-unused-vars": ["error", { argsIgnorePattern: "^_", caughtErrors: "none" }],
      "no-empty": ["error", { allowEmptyCatch: true }],
      "complexity": ["warn", 20],
      "max-depth": ["warn", 4]
    }
  },
  {
    basePath: repositoryRoot,
    files: ["tests/OpenKustoExplorer.BrowserSmoke/**/*.{js,mjs}"],
    languageOptions: {
      globals: { ...globals.node, ...globals.browser }
    }
  },
  {
    basePath: repositoryRoot,
    files: ["src/OpenKustoExplorer.Web/**/*.razor.js"],
    languageOptions: {
      globals: { Blazor: "readonly" }
    }
  }
]);