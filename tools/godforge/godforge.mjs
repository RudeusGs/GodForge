#!/usr/bin/env node
import fs from 'node:fs'
import path from 'node:path'
import { session } from './session.mjs'
import { assetPath, atomicWrite, boundedRead, byteLimit, checked, digest, git, manifestFile, uuid, validateManifest, verifyType } from './workspace.mjs'

const usage = 'godforge login EMAIL | logout | init PROJECT-ID | scan | status | prepare PATH [owner|project|organization|selected|public] | rename OLD NEW | remove PATH | hydrate'
const [command, ...args] = process.argv.slice(2)

function trustedOrigin() {
  const url = new URL(process.env.GODFORGE_API || '')
  if (url.href !== url.origin + '/' || (url.protocol !== 'https:' &&
      !(url.protocol === 'http:' && ['localhost', '127.0.0.1', '[::1]'].includes(url.hostname))))
    throw Error('Set GODFORGE_API to the trusted HTTPS origin, or a loopback development origin.')
  return url.origin
}

async function api(route, options = {}, raw = false) {
  const token = await session(trustedOrigin(), 'access')
  const response = await fetch(trustedOrigin() + '/api/v1/' + route, {
    ...options, headers: { ...options.headers, Authorization: 'Bearer ' + token },
    redirect: 'error', signal: AbortSignal.timeout(90000)
  })
  if (!response.ok) {
    await response.body?.cancel()
    const message = { 401: 'Sign in again.', 403: 'Access denied.', 404: 'Resource is unavailable or restricted.',
      409: 'Version or policy changed. Review the latest state.' }[response.status] || 'The service could not complete the request.'
    throw Error(message)
  }
  const chunks = []
  let length = 0
  for await (const chunk of response.body) {
    length += chunk.byteLength
    if (length > (raw ? byteLimit : 4 * 1024 * 1024)) throw Error('Response exceeds the size limit.')
    chunks.push(chunk)
  }
  const bytes = Buffer.concat(chunks)
  return raw ? bytes : JSON.parse(bytes.toString()).data
}

function readOptional(root, relative) {
  const file = checked(root, relative)
  return fs.existsSync(file) ? boundedRead(file, 2 * 1024 * 1024).toString('utf8') : null
}

function saveText(root, relative, previous, text) {
  atomicWrite(root, relative, text, () => {
    if (readOptional(root, relative) !== previous) throw Error('A local file changed. Retry the operation.')
  }, previous === null)
}

function requireUntracked(name) {
  if (git(['ls-files', '--stage', '--', name]).trim()) throw Error('This asset is in the Git index. Review historical exposure and untrack it first.')
}

function ignored(name) {
  // check-ignore rejects Git's literal pathspec magic; our accepted paths contain no pattern metacharacters.
  try {
    return git(['-c', 'core.ignorecase=false', 'check-ignore', '--no-index', '--', name]).trim().length > 0
  } catch (error) {
    if (error.status === 1) return false
    throw error
  }
}

function ensureIgnore(root, name) {
  requireUntracked(name)
  const previous = readOptional(root, '.gitignore')
  const rule = '/' + name
  if (!(previous || '').split(/\r?\n/).includes(rule)) {
    saveText(root, '.gitignore', previous, (previous || '').replace(/\n?$/, '\n') + rule + '\n')
  }
  if (!ignored(name)) throw Error('A nested Git ignore rule allows staging this path. Review the rules and retry.')
}

async function main() {
  if (!command || command === '--help' || command === 'help') return console.log(usage)
  if (command === 'login' || command === 'logout') {
    await session(trustedOrigin(), command, args[0])
    return console.log(command === 'login' ? 'Signed in.' : 'Signed out.')
  }
  const root = fs.realpathSync(git(['rev-parse', '--show-toplevel']).trim())
  if (fs.realpathSync('.') !== root) throw Error('Run this command at the repository root.')
  if (command === 'scan') {
    const names = git(['ls-files', '-z', '--cached', '--others', '--exclude-standard']).split('\0').filter(Boolean)
    for (const name of names) {
      try { assetPath(name) } catch { continue }
      console.log(name)
    }
    return
  }
  const privateRoot = fs.realpathSync(git(['rev-parse', '--absolute-git-dir']).trim())
  const bindingFile = 'godforge/binding.json'
  const bindingText = readOptional(privateRoot, bindingFile)
  const bind = command === 'init'
  if (bind && (args.length !== 1 || !uuid(args[0]))) throw Error(usage)
  if (!bind && !bindingText) throw Error('Initialize this checkout with its GodForge project ID first.')
  const binding = bind ? { projectId: args[0], origin: trustedOrigin() } : JSON.parse(bindingText)
  if (!uuid(binding.projectId) || binding.origin !== trustedOrigin()) throw Error('Project or trusted API origin differs from initialization.')
  const project = 'projects/' + binding.projectId
  const repo = await api(project + '/repository')
  if (!repo || !uuid(repo.id) || repo.projectId !== binding.projectId || repo.mode?.toLowerCase() !== 'hosted') throw Error('A managed hosted repository is required.')
  const remote = git(['remote', 'get-url', 'origin']).trim().replace(/\/$/, '')
  if (![repo.cloneUrl, repo.sshCloneUrl].filter(Boolean).some(url => url.replace(/\/$/, '') === remote))
    throw Error('The Git origin differs from this project’s hosted clone URLs.')
  if (bind) {
    binding.repositoryId = repo.id
    if (bindingText && JSON.parse(bindingText).repositoryId !== repo.id) throw Error('Checkout already belongs to another repository.')
    saveText(privateRoot, bindingFile, bindingText, JSON.stringify(binding))
    console.log('Checkout linked. Direct-push enforcement requires separate server verification.')
    return
  }
  if (binding.repositoryId !== repo.id) throw Error('Repository binding changed.')
  const original = readOptional(root, manifestFile)
  const manifest = validateManifest(original === null ? { schemaVersion: 1, repositoryId: repo.id, assets: [] } : JSON.parse(original), repo.id)
  const manifestSave = () => {
    validateManifest(manifest, repo.id)
    manifest.assets.sort((a, b) => a.path < b.path ? -1 : a.path > b.path ? 1 : 0)
    saveText(root, manifestFile, original, JSON.stringify(manifest, null, 2) + '\n')
  }
  const stateFile = 'godforge/worktree.json'
  let stateText = readOptional(privateRoot, stateFile)
  const state = new Map(Object.entries(JSON.parse(stateText || '{}')))
  const remember = (name, sha) => {
    state.set(name, sha)
    const next = JSON.stringify(Object.fromEntries(state))
    saveText(privateRoot, stateFile, stateText, next)
    stateText = next
  }
  const find = name => manifest.assets.find(entry => entry.path === name)
  if (command === 'status') {
    for (const ref of manifest.assets) {
      const file = checked(root, ref.path)
      const status = !fs.existsSync(file) ? 'missing locally' : state.get(ref.path) === digest(boundedRead(file, byteLimit)) ? 'matches last local operation' : 'changed or unverified'
      console.log(status + '  ' + ref.path + '  v' + ref.versionNumber)
    }
    for (const name of state.keys()) if (!find(name) && fs.existsSync(checked(root, assetPath(name)))) console.log('retained from another revision  ' + name)
    return
  }
  if (command === 'hydrate') {
    const sha = git(['rev-parse', '--verify', 'HEAD^{commit}']).trim()
    if (!original || git(['show', sha + ':' + manifestFile]) !== original.replaceAll('\r\n', '\n'))
      throw Error('Commit or restore local manifest changes before hydration.')
    const resolved = await api(project + '/repository/asset-manifest?commitSha=' + sha)
    if (!Array.isArray(resolved)) throw Error('Invalid revision response.')
    const byPath = new Map(resolved.map(item => [item.logicalPath.replace(/^res:\/\//, ''), item]))
    for (const ref of manifest.assets) {
      const entry = byPath.get(ref.path)
      if (!entry || entry.vaultAssetId !== ref.assetId || entry.versionNumber !== ref.versionNumber) {
        console.error('Unavailable or restricted  ' + ref.path)
        process.exitCode = 1
        continue
      }
      requireUntracked(ref.path)
      if (!ignored(ref.path)) throw Error('Restore the committed ignore rule before hydrating ' + ref.path)
      const endpoint = project + '/assets/' + ref.assetId
      const grant = await api(endpoint + '/download', { method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({versionNumber: ref.versionNumber}) })
      const sha256 = grant.sha256Hash?.toLowerCase()
      if (!/^[a-f\d]{64}$/.test(sha256) || sha256 !== entry.sha256Hash?.toLowerCase() ||
          grant.assetId !== ref.assetId || grant.versionNumber !== ref.versionNumber) throw Error('Inconsistent asset version.')
      const target = checked(root, ref.path)
      const previous = fs.existsSync(target) ? digest(boundedRead(target, byteLimit)) : null
      if (previous === sha256) { remember(ref.path, sha256); continue }
      if (previous !== null && previous !== state.get(ref.path)) throw Error('Local edits or unrelated file at ' + ref.path)
      const bytes = await api(endpoint + '/content?version=' + ref.versionNumber, {}, true)
      if (digest(bytes) !== sha256) throw Error('Downloaded checksum differs from the authorized version.')
      verifyType(ref.path, bytes)
      atomicWrite(root, ref.path, bytes, () => {
        if (git(['rev-parse', 'HEAD']).trim() !== sha || readOptional(root, manifestFile) !== original) throw Error('Checkout changed during hydration.')
        requireUntracked(ref.path)
        if (previous !== null && digest(boundedRead(target, byteLimit)) !== previous) throw Error('Local content changed during hydration.')
      }, previous === null)
      remember(ref.path, sha256)
      console.log('Restored  ' + ref.path)
    }
    return
  }
  const name = assetPath(args[0])
  const ref = find(name)
  if (command === 'remove' && ref && args.length === 1) {
    manifest.assets = manifest.assets.filter(item => item !== ref)
    manifestSave()
    return
  }
  if (command === 'rename' && ref && args.length === 2) {
    const dest = assetPath(args[1])
    if (path.extname(dest).toLowerCase() !== path.extname(name).toLowerCase()) throw Error('Rename must retain the asset type.')
    ensureIgnore(root, dest)
    ref.path = dest
    manifestSave()
    if (state.has(name)) remember(dest, state.get(name))
    return
  }
  if (command !== 'prepare' || args.length > 2) throw Error(usage)
  const declaredVisibility = args[1]
  if (declaredVisibility && !['owner', 'project', 'organization', 'selected', 'public'].includes(declaredVisibility)) throw Error('Invalid visibility.')
  ensureIgnore(root, name)
  const bytes = boundedRead(checked(root, name), byteLimit)
  verifyType(name, bytes)
  const hash = digest(bytes)
  let logicalPath = 'res://' + name
  let visibility = declaredVisibility || 'owner'
  if (ref) {
    const detail = await api(project + '/assets/' + ref.assetId)
    logicalPath = detail.asset.logicalPath
    visibility = detail.asset.visibility
    if (declaredVisibility && visibility !== declaredVisibility) throw Error('Update the existing asset policy before preparing.')
    const version = detail.versions.find(item => item.versionNumber === ref.versionNumber)
    if (version?.quarantineStatus === 'Clean' && version.sha256Hash.toLowerCase() === hash) {
      remember(name, hash)
      return console.log('Existing immutable version matches.')
    }
  }
  const form = new FormData()
  form.set('file', new Blob([bytes]), path.posix.basename(logicalPath))
  form.set('logicalPath', logicalPath)
  form.set('visibility', visibility)
  form.set('repositoryId', repo.id)
  if (ref) form.set('expectedAssetId', ref.assetId)
  form.set('expectedVersionNumber', String(ref?.versionNumber || 0))
  const result = await api(project + '/assets', { method: 'POST', body: form })
  if (result.projectId !== binding.projectId || result.latestSha256?.toLowerCase() !== hash ||
      result.status !== 'Active' || result.visibility !== visibility || (ref && ref.assetId !== result.id))
    throw Error('Upload did not confirm the expected immutable version and policy.')
  requireUntracked(name)
  if (!ignored(name)) throw Error('Ignore rule changed during upload.')
  const next = {path: name, assetId: result.id, versionNumber: result.currentVersionNumber}
  if (ref) Object.assign(ref, next)
  else manifest.assets.push(next)
  manifestSave()
  remember(name, hash)
  console.log('Prepared ' + name + ' v' + next.versionNumber + '. Review and commit the manifest and ignore rules.')
}

main().catch(error => {
  // Never forward subprocess output, response bodies, credentials or provider URLs.
  const unsafe = error instanceof TypeError || error instanceof SyntaxError || error.code || error.status || error.cmd || error.name === 'TimeoutError'
  console.error(unsafe ? 'Operation failed. Check connectivity, checkout state, file permissions and session, then retry.' : error.message)
  process.exitCode = 1
})
