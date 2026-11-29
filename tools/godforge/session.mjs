import { execFileSync } from 'node:child_process'
import fs from 'node:fs'
import os from 'node:os'
import path from 'node:path'
import { StringDecoder } from 'node:string_decoder'
import { atomicWrite, boundedRead, digest } from './workspace.mjs'

function sessionRoot() {
  if (process.platform !== 'win32') throw Error('Saved CLI sessions require Windows. Supply a short-lived GODFORGE_TOKEN on other platforms.')
  const root = path.join(os.homedir(), '.godforge', 'sessions')
  fs.mkdirSync(root, { recursive: true, mode: 0o700 })
  return root
}

function crypt(mode, value) {
  const prelude = '$ErrorActionPreference="Stop";Add-Type -AssemblyName System.Security;$s=[Console]::In.ReadToEnd();'
  const suffix = mode === 'save'
    ? '$b=[Text.Encoding]::UTF8.GetBytes($s);[Convert]::ToBase64String([Security.Cryptography.ProtectedData]::Protect($b,$null,"CurrentUser"))'
    : '$b=[Convert]::FromBase64String($s);[Text.Encoding]::UTF8.GetString([Security.Cryptography.ProtectedData]::Unprotect($b,$null,"CurrentUser"))'
  return execFileSync(path.join(process.env.SystemRoot, 'System32/WindowsPowerShell/v1.0/powershell.exe'),
    ['-NoProfile', '-NonInteractive', '-Command', prelude + suffix], {
      input: value, encoding: 'utf8', stdio: ['pipe', 'pipe', 'pipe'], timeout: 20000
    }).trim()
}

async function password() {
  const input = process.stdin
  if (!input.isTTY) throw Error('Interactive login requires a terminal.')
  process.stderr.write('GodForge password: ')
  const decoder = new StringDecoder('utf8')
  let value = ''
  input.setRawMode(true)
  try {
    for await (const chunk of input.iterator({destroyOnReturn: false})) {
      for (const ch of decoder.write(chunk)) {
        if (ch === '\r' || ch === '\n') return value
        if (ch === '\x03') throw Error('Sign-in cancelled.')
        if (ch === '\b' || ch === '\x7f') value = Array.from(value).slice(0, -1).join('')
        else if (ch >= ' ' && value.length < 2048) value += ch
      }
    }
    throw Error('Sign-in interrupted.')
  } finally { input.setRawMode(false); input.pause(); process.stderr.write('\n') }
}

export async function session(origin, action, email) {
  if (action === 'access' && process.env.GODFORGE_TOKEN) return process.env.GODFORGE_TOKEN
  const root = sessionRoot()
  const name = digest(origin) + '.dpapi'
  const file = path.join(root, name)
  const lock = path.join(root, name + '.lock')
  let fd
  try { fd = fs.openSync(lock, 'wx', 0o600) }
  catch (err) {
    if (err.code === 'EEXIST') throw Error('Another CLI session operation is active. After an interrupted process, remove its session lock and sign in again.')
    throw err
  }
  try {
    let body, route, headers
    if (action === 'login') {
      if (!email) throw Error('Pass your account email to login.')
      route = 'login'
      body = JSON.stringify({email, password: await password(), deviceName: 'GodForge CLI'})
      headers = {'Content-Type': 'application/json'}
    } else {
      if (!fs.existsSync(file)) throw Error('Sign in with login EMAIL or supply GODFORGE_TOKEN.')
      const old = JSON.parse(crypt('read', boundedRead(file, 64000).toString()))
      if (action === 'logout') {
        const res = await fetch(origin + '/api/v1/auth/logout', {method: 'POST', headers: {Authorization: 'Bearer ' + old.accessToken},
          redirect: 'error', signal: AbortSignal.timeout(30000)})
        if (!res.ok) throw Error('Sign-out failed. Revoke the CLI session in account settings.')
        fs.unlinkSync(file)
        return
      }
      if (Date.parse(old.accessTokenExpiresAt) > Date.now() + 30000) return old.accessToken
      route = 'refresh'
      headers = {Cookie: old.cookie}
    }
    const response = await fetch(origin + '/api/v1/auth/' + route, {method: 'POST', headers, body, redirect: 'error', signal: AbortSignal.timeout(30000)})
    if (!response.ok) throw Error('GodForge sign-in or renewal failed. Check your credentials and sign in again.')
    const cookie = response.headers.getSetCookie().find(c => c.startsWith('godforge_refresh='))?.split(';')[0]
    const data = (await response.json()).data
    if (!cookie || !data?.accessToken || !Date.parse(data.accessTokenExpiresAt)) throw Error('Incomplete session response.')
    atomicWrite(root, name, crypt('save', JSON.stringify({cookie, accessToken: data.accessToken, accessTokenExpiresAt: data.accessTokenExpiresAt})))
    return data.accessToken
  } finally { fs.closeSync(fd); fs.unlinkSync(lock) }
}
