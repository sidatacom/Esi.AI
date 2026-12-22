import { copyFile, mkdir, readdir, rm } from "node:fs/promises";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { build } from "esbuild";

const projectDirectory = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..");
const outputDirectory = path.join(projectDirectory, "wwwroot", "js", "avatar-runtime");
const packageDirectory = path.join(projectDirectory, "node_modules");

async function findLicense(packageName) {
    const packagePath = path.join(packageDirectory, packageName);
    const entries = await readdir(packagePath);
    const licenseName = entries.find((entry) => /^license(\.md|\.txt)?$/i.test(entry));
    if (!licenseName) {
        throw new Error(`No license file was found in ${packageName}.`);
    }

    return path.join(packagePath, licenseName);
}

await rm(outputDirectory, { recursive: true, force: true });
await mkdir(outputDirectory, { recursive: true });
await build({
    entryPoints: [path.join(projectDirectory, "scripts", "avatarScene.js")],
    outfile: path.join(outputDirectory, "avatarScene.js"),
    bundle: true,
    minify: true,
    format: "esm",
    platform: "browser",
    target: "es2022",
    legalComments: "none"
});

await copyFile(
    await findLicense("three"),
    path.join(outputDirectory, "LICENSE-three"));
await copyFile(
    path.join(projectDirectory, "scripts", "licenses", "meshoptimizer-LICENSE.txt"),
    path.join(outputDirectory, "LICENSE-meshoptimizer"));
