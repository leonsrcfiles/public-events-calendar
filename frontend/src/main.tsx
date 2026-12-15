import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
// Self-hosted fonts (no Google Fonts request needed)
import '@fontsource/codystar/400.css' // marquee title only
import '@fontsource-variable/archivo/wdth.css' // everything else
import './index.css'
import App from './App.tsx'
import { AdminProvider } from './auth/AdminProvider.tsx'
import { msalInstance } from './auth/authConfig.ts'
import { ComingSoon } from './components/ComingSoon.tsx'
import { showComingSoon } from './launch.ts'

async function start() {
  if (showComingSoon()) {
    createRoot(document.getElementById('root')!).render(
      <StrictMode>
        <ComingSoon />
      </StrictMode>,
    )
    return
  }

  if (msalInstance) {
    await msalInstance.initialize()
    const result = await msalInstance.handleRedirectPromise()
    const account = result?.account ?? msalInstance.getAllAccounts()[0]
    if (account) msalInstance.setActiveAccount(account)
  }

  createRoot(document.getElementById('root')!).render(
    <StrictMode>
      <AdminProvider>
        <App />
      </AdminProvider>
    </StrictMode>,
  )
}

void start()
