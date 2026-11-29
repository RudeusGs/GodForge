import { execFileSync } from 'node:child_process'
import { createHash, randomUUID } from 'node:crypto'
import fs from 'node:fs'
import path from 'node:path'

export const manifestFile = '.godforge/assets.json'
export const byteLimit = 50 * 1024 * 1024
export const digest = bytes => createHash('sha256').update(bytes).digest('hex')
export const uuid = value => typeof value === 'string' && /^[\da-f]{8}(?:-[\da-f]{4}){3}-[\da-f]{12}$/i.test(value)
const excluded = /^(?:addons|node_modules|build|dist|bin|obj|temp|cache|con|prn|aux|nul|(?:com|lpt)[1-9])(?:\.|$)/i
const supported = /\.(?:png|jpe?g|webp|wav|ogg|glb|ttf|otf)$/i

export function assetPath(value) {
  if (typeof value !== 'string' || value.length > 460 || !supported.test(value) ||
      value.split('/').some(part => !/^[\p{L}\p{N}_-][\p{L}\p{N}_ .-]*$/u.test(part) ||
        /[ .]$/.test(part) || excluded.test(part) || part !== part.normalize('NFC'))) {
    throw Error('Use a portable, project-relative supported asset path.')
  }
  return value
}

export function validateManifest(input, repositoryId) {
  if (!input || Object.keys(input).sort().join() !== 'assets,repositoryId,schemaVersion' ||
      input.schemaVersion !== 1 || input.repositoryId !== repositoryId ||
      !Array.isArray(input.assets) || input.assets.length > 4096)
    throw Error('Manifest schema or repository binding is invalid.')
  const paths = new Set()
  for (const entry of input.assets) {
    if (!entry || Object.keys(entry).sort().join() !== 'assetId,path,versionNumber' ||
        !uuid(entry.assetId) || !Number.isSafeInteger(entry.versionNumber) || entry.versionNumber <= 0)
      throw Error('Invalid asset version reference.')
    const key = assetPath(entry.path).toLowerCase()
    if (paths.has(key)) throw Error('Duplicate asset path in manifest.')
    paths.add(key)
  }
  for (const key of paths) {
    let parent = path.posix.dirname(key)
    while (parent !== '.') {
      if (paths.has(parent)) throw Error('Manifest path conflicts with a directory.')
      parent = path.posix.dirname(parent)
    }
  }
  return input
}

export function git(args, cwd = process.cwd()) {
  const env = { ...process.env }
  delete env.GODFORGE_TOKEN
  const result = execFileSync('git', ['-c', 'core.fsmonitor=false', ...args], {
    cwd, encoding: 'utf8', env, maxBuffer: 8 * 1024 * 1024, timeout: 30000, stdio: ['ignore', 'pipe', 'pipe']
  })
  return result
}

export function checked(root, relative, createParents = false) {
  let current = root
  const parts = relative.split('/')
  for (let i = 0; i < parts.length; i++) {
    current = path.join(current, parts[i])
    let stat = fs.lstatSync(current, { throwIfNoEntry: false })
    const directory = i < parts.length - 1
    if (!stat && directory && createParents) {
      fs.mkdirSync(current)
      stat = fs.lstatSync(current)
    }
    if (stat && (stat.isSymbolicLink() || (directory ? !stat.isDirectory() : !stat.isFile())))
      throw Error('An asset or metadata path crosses a link or unexpected file type.')
    if (directory && fs.existsSync(path.join(current, '.git'))) throw Error('Nested Git working tree.')
  }
  return current
}

export function boundedRead(file, max) {
  const fd = fs.openSync(file, fs.constants.O_RDONLY | (fs.constants.O_NOFOLLOW || 0))
  try {
    const size = fs.fstatSync(fd).size
    if (size > max) throw Error('File exceeds the size limit.')
    const bytes = Buffer.alloc(size)
    let pos = 0
    while (pos < size) {
      const n = fs.readSync(fd, bytes, pos, size - pos)
      if (!n) throw Error('File changed while reading.')
      pos += n
    }
    if (fs.fstatSync(fd).size !== size) throw Error('File changed while reading.')
    return bytes
  } finally { fs.closeSync(fd) }
}

export function atomicWrite(root, relative, bytes, beforeReplace = () => {}, exclusive = false) {
  const target = checked(root, relative, true)
  const scratch = path.join(path.dirname(target), '.godforge-' + randomUUID() + '.tmp')
  fs.writeFileSync(scratch, bytes, { flag: 'wx', mode: 0o600 })
  try {
    checked(root, relative)
    beforeReplace()
    if (exclusive) fs.linkSync(scratch, target)
    else fs.renameSync(scratch, target)
  } finally { fs.rmSync(scratch, { force: true }) }
}

export function verifyType(name, bytes) {
  const magic = bytes.subarray(0, 12)
  const matches = {
    '.png': magic.subarray(0, 8).toString('hex') === '89504e470d0a1a0a',
    '.jpg': magic.subarray(0, 3).toString('hex') === 'ffd8ff',
    '.jpeg': magic.subarray(0, 3).toString('hex') === 'ffd8ff',
    '.ogg': magic.toString('latin1', 0, 4) === 'OggS',
    '.glb': magic.toString('latin1', 0, 4) === 'glTF',
    '.wav': magic.toString('latin1', 0, 4) === 'RIFF' && magic.toString('latin1', 8) === 'WAVE',
    '.webp': magic.toString('latin1', 0, 4) === 'RIFF' && magic.toString('latin1', 8) === 'WEBP',
    '.ttf': magic.subarray(0, 4).toString('hex') === '00010000',
    '.otf': magic.toString('latin1', 0, 4) === 'OTTO'
  }
  if (!matches[path.extname(name).toLowerCase()]) throw Error('Asset signature and file type differ.')
}
