import { strict as assert } from 'node:assert'
import { execFile } from 'node:child_process'
import fs from 'node:fs'
import http from 'node:http'
import os from 'node:os'
import path from 'node:path'
import { fileURLToPath } from 'node:url'
import { promisify } from 'node:util'
import test from 'node:test'
import { assetPath, checked, digest, git, manifestFile, validateManifest, verifyType } from './workspace.mjs'

const run = promisify(execFile)
const cli = fileURLToPath(new URL('./godforge.mjs', import.meta.url))
const repoId = '10000000-0000-0000-0000-000000000001'
const projectId = '20000000-0000-0000-0000-000000000001'
const assetId = '30000000-0000-0000-0000-000000000001'
const png = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jS1sAAAAASUVORK5CYII=', 'base64')
const relative = 'assets/hero.png'

test('validates allowed portable asset paths, manifest identity and file signatures', () => {
  for (const name of ['.git/file.png', 'assets/../hero.png', 'assets/file.gd', '/hero.png', 'assets/CON.png', 'C:/foo.png', 'addons/tool.png'])
    assert.throws(() => assetPath(name))
  verifyType(relative, png)
  assert.throws(() => verifyType(relative, Buffer.alloc(3)))
  const ref = {path: relative, assetId, versionNumber: 1}
  const manifest = {schemaVersion: 1, repositoryId: repoId, assets: [ref]}
  validateManifest(manifest, repoId)
  assert.throws(() => validateManifest(manifest, projectId))
  assert.throws(() => validateManifest({...manifest, assets: [ref, {...ref, path: relative.toUpperCase()}]}, repoId))
})

test('rejects a directory junction in a hydration path', t => {
  const tmp = fs.mkdtempSync(path.join(os.tmpdir(), 'godforge-path-'))
  t.after(() => fs.rmSync(tmp, {recursive: true, force: true}))
  fs.mkdirSync(path.join(tmp, 'other'))
  fs.symlinkSync(path.join(tmp, 'other'), path.join(tmp, 'assets'), 'junction')
  assert.throws(() => checked(tmp, relative))
})

test('CLI prepares, commits and restores a specific immutable reference using real Git', async t => {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'godforge-cli-'))
  t.after(() => fs.rmSync(root, {recursive: true, force: true}))
  const gitRun = args => git(args, root)
  gitRun(['init'])
  gitRun(['config', 'user.email', 'local@example.invalid'])
  gitRun(['config', 'user.name', 'CLI test'])
  gitRun(['config', 'commit.gpgsign', 'false'])
  gitRun(['config', 'core.hooksPath', path.join(root, '.git', 'no-hooks')])
  const cloneUrl = 'https://git.example.invalid/teams/project.git'
  gitRun(['remote', 'add', 'origin', cloneUrl])
  let uploaded = false
  let available = true
  let correct = true
  const fixture = http.createServer(async (req, res) => {
    function reply(data, status = 200) { res.writeHead(status); res.end(JSON.stringify({data})) }
    try {
      assert.equal(req.headers.authorization, 'Bearer unit-test')
      const url = new URL(req.url, 'http://localhost')
      if (url.pathname.endsWith('/repository')) return reply({id: repoId, projectId, mode: 'Hosted', cloneUrl})
      if (url.pathname.endsWith('/assets')) {
        const form = await new Response(req, {headers: {'content-type': req.headers['content-type']}}).formData()
        assert.equal(form.get('repositoryId'), repoId)
        assert.equal(form.get('expectedVersionNumber'), '0')
        assert.deepEqual(Buffer.from(await form.get('file').arrayBuffer()), png)
        uploaded = true
        return reply({id: assetId, projectId, latestSha256: digest(png), visibility: 'owner', status: 'Active', currentVersionNumber: 1}, 201)
      }
      if (url.pathname.endsWith('/asset-manifest')) {
        assert.equal(url.searchParams.get('commitSha'), gitRun(['rev-parse', 'HEAD']).trim())
        return reply(available ? [{logicalPath: 'res://' + relative, vaultAssetId: assetId, versionNumber: 1, sha256Hash: digest(png)}] : [])
      }
      if (url.pathname.endsWith('/download')) return reply({assetId, sha256Hash: digest(png), versionNumber: 1})
      if (url.pathname.endsWith('/content')) {
        assert.equal(url.searchParams.get('version'), '1')
        return res.end(correct ? png : Buffer.from('incomplete'))
      }
      reply(null, 404)
    } catch { reply(null, 500) }
  })
  await new Promise(resolve => fixture.listen(0, '127.0.0.1', resolve))
  t.after(() => fixture.close())
  const exec = (...args) => run(process.execPath, [cli, ...args], {cwd: root,
    env: {...process.env, GODFORGE_API: 'http://127.0.0.1:' + fixture.address().port, GODFORGE_TOKEN: 'unit-test'}})
  await exec('init', projectId)
  const local = path.join(root, relative)
  fs.mkdirSync(path.dirname(local))
  fs.writeFileSync(local, png)
  gitRun(['add', '--', relative])
  await assert.rejects(exec('prepare', relative), /Git index/)
  assert.equal(uploaded, false)
  gitRun(['rm', '--cached', '--', relative])
  assert.match((await exec('scan')).stdout, /hero.png/)
  await exec('prepare', relative)
  assert.equal(uploaded, true)
  assert.deepEqual(fs.readFileSync(local), png)
  gitRun(['add', '.'])
  gitRun(['commit', '-m', 'Store immutable reference'])
  assert.deepEqual(gitRun(['ls-tree', '-r', '--name-only', 'HEAD']).trim().split('\n').sort(), ['.gitignore', manifestFile].sort())
  fs.unlinkSync(local)
  available = false
  await assert.rejects(exec('hydrate'), /restricted/)
  assert.equal(fs.existsSync(local), false)
  available = true
  correct = false
  await assert.rejects(exec('hydrate'), /checksum/)
  assert.equal(fs.existsSync(local), false)
  correct = true
  await exec('hydrate')
  assert.deepEqual(fs.readFileSync(local), png)
  fs.writeFileSync(local, 'unsaved')
  await assert.rejects(exec('hydrate'), /Local edits/)
  assert.equal(fs.readFileSync(local, 'utf8'), 'unsaved')
  await exec('remove', relative)
  assert.equal(JSON.parse(fs.readFileSync(path.join(root, manifestFile))).assets.length, 0)
  assert.equal(fs.readFileSync(local, 'utf8'), 'unsaved')
})
