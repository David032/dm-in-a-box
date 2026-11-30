package org.dminabox.config;

import org.springframework.beans.factory.annotation.Value;
import org.springframework.context.annotation.Bean;
import org.springframework.context.annotation.Configuration;
import org.springframework.security.config.annotation.web.builders.HttpSecurity;
import org.springframework.security.core.userdetails.User;
import org.springframework.security.core.userdetails.UserDetailsService;
import org.springframework.security.crypto.bcrypt.BCryptPasswordEncoder;
import org.springframework.security.crypto.password.PasswordEncoder;
import org.springframework.security.provisioning.InMemoryUserDetailsManager;
import org.springframework.security.web.SecurityFilterChain;

/**
 * Protects the single private campaign with one environment-configured account.
 */
@Configuration
public class SecurityConfiguration {
    private final String username;
    private final String password;

    /**
     * Creates authentication configuration from deployment-only credentials.
     *
     * @param username the sole campaign player's username
     * @param password the sole campaign player's password
     */
    public SecurityConfiguration(
            @Value("${campaign.auth.username}") String username,
            @Value("${campaign.auth.password}") String password) {
        this.username = username;
        this.password = password;
    }

    /**
     * Configures authenticated access, form login, CSRF protection, and logout.
     *
     * @param http Spring Security's HTTP security builder
     * @return the application security filter chain
     * @throws Exception if the security chain cannot be configured
     */
    @Bean
    SecurityFilterChain securityFilterChain(HttpSecurity http) throws Exception {
        http.authorizeHttpRequests(authorize -> authorize
                        .requestMatchers("/actuator/health", "/actuator/health/**", "/login", "/css/**").permitAll()
                        .anyRequest().authenticated())
                .formLogin(form -> form.defaultSuccessUrl("/", true))
                .logout(logout -> logout.logoutSuccessUrl("/login?logout"));
        return http.build();
    }

    /**
     * Creates the only in-memory player account; no account data leaves the deployment.
     *
     * @param passwordEncoder encoder used for the configured password
     * @return the player's in-memory account service
     */
    @Bean
    UserDetailsService userDetailsService(PasswordEncoder passwordEncoder) {
        if (username == null || username.isBlank() || password == null || password.length() < 16) {
            throw new IllegalStateException("Set APP_USERNAME and an APP_PASSWORD of at least 16 characters.");
        }
        return new InMemoryUserDetailsManager(User.withUsername(username)
                .password(passwordEncoder.encode(password))
                .roles("PLAYER")
                .build());
    }

    /**
     * Supplies a one-way password encoder for the in-memory account.
     *
     * @return BCrypt password encoder
     */
    @Bean
    PasswordEncoder passwordEncoder() {
        return new BCryptPasswordEncoder();
    }
}
